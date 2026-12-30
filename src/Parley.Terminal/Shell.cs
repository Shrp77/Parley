using Parley.Setup;
using System.Drawing;
using System.Text;
using Parley.Client;
using Parley.Client.Files;
using Parley.Client.Finding;
using Parley.Client.Rendering;
using Parley.Client.Seating;
using Parley.Client.Views;
using Parley.Configuration;
using Parley.Core;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Parley.Terminal;

/// <summary>
/// The whole surface: three views built from four regions, a status line, and the reads that fill
/// them.
/// </summary>
/// <remarks>
/// <para>
/// <b>One view at a time.</b> Projects, a project, a conversation or a project's settings;
/// <see cref="Panes"/> says which regions each one shows.
/// </para>
/// <para>
/// <b>Side by side above the threshold, stacked below it.</b> The same view objects either
/// way, so a test that finds a region by its title finds it in both. Nothing is silently dropped
/// at a narrow width.
/// </para>
/// <para>
/// <b>The reads are the caller's to trigger.</b> Nothing here polls. A surface that refreshed on
/// a timer would move somebody's selection under their hand, and the one thing that must survive
/// a redraw is where the person is — which is why each region keeps its selection by name rather
/// than by position.
/// </para>
/// </remarks>
internal sealed partial class Shell : Window
{
    /// <summary>The width at which the four regions stop fitting side by side.</summary>
    /// <remarks>
    /// <para>
    /// A test drives one column either side of it rather than trusting it. The number is a constant
    /// rather than a calculation because a layout that rearranged itself at a width nobody could
    /// name would be untestable at its own boundary.
    /// </para>
    /// <para>
    /// Eighty: a project's two panes side by side need about that much before either is worth reading.
    /// </para>
    /// </remarks>
    internal const int Threshold = 80;

    /// <summary>What the status line always says, before the region's name.</summary>
    internal const string FocusPrefix = "Focus: ";

    /// <summary>
    /// The key that lists what the focused region can do.
    /// </summary>
    /// <remarks>
    /// It is also how the actions are reachable by mouse: the list it opens is a menu, and every
    /// entry in it is selectable with the pointer. contracts/surface.md asks for exactly that — no
    /// action exists only as a key — and a status line is not clickable.
    /// </remarks>
    internal const char ActionsKey = '?';

    /// <summary>What the menu of actions is called.</summary>
    internal const string ActionsTitle = "What this region can do";

    /// <summary>
    /// How the status line names the key that goes back.
    /// </summary>
    /// <remarks>
    /// Written out rather than derived from <c>Key.Esc</c>, whose own rendering is the toolkit's
    /// business and has been <c>Esc</c>, <c>Escape</c> and <c>ESC</c> across versions. What is on
    /// the status line has to match what is on somebody's keyboard, not what a library calls it.
    /// </remarks>
    internal const string BackStroke = "Esc";

    /// <summary>How many rows the menu bar takes, which is one and always.</summary>
    /// <remarks>
    /// Named rather than written as <c>1</c> at five sites, because the five have to agree: the panes
    /// start below it and their heights are computed from what is left. A literal in four of five places
    /// is how a row comes to be counted twice or not at all.
    /// </remarks>
    internal const int BarRows = 1;

    /// <summary>The most rows the message line may take.</summary>
    /// <remarks>
    /// A paragraph, which is what <see cref="FormDialog.Deepest"/> settles on for the same
    /// question and for the same reason: a screen is one screen, and a message free to grow
    /// without limit would push the regions somebody opened this to read off the top of it.
    /// Whatever does not fit is one keystroke away in <see cref="Saying"/>, which scrolls.
    /// </remarks>
    internal const int MessageDeepest = 8;

    /// <summary>How many rows the regions keep whatever is being said.</summary>
    /// <remarks>
    /// A frame is two rows and a list of nothing is not a list, so six is the least that still
    /// reads as a region. On a short terminal this is what bounds the message rather than
    /// <see cref="MessageDeepest"/>.
    /// </remarks>
    internal const int LeastRegionRows = 6;

    /// <summary>What the line's send is called.</summary>
    internal const string SendTitle = "Send what you wrote";

    /// <summary>What adding a line break is called.</summary>
    internal const string BreakTitle = "Start a new line";

    /// <summary>The other way to add one, for a terminal that cannot tell the chord from a bare Enter.</summary>
    internal const string BreakAlso = "or Ctrl+Enter, or type a backslash and press Enter";

    /// <summary>Adds a line break to what is being written.</summary>
    /// <returns>When it has been added.</returns>
    private Task BreakLine()
    {
        Line.Break();

        return Task.CompletedTask;
    }

    /// <summary>Records who the line in this conversation goes to, so a restart keeps it.</summary>
    /// <remarks>
    /// Called wherever the recipients change. Everyone is recorded as nothing, including a line that was narrowed and
    /// then ticked back to every participant — otherwise a remembered list would quietly leave out an agent that joins
    /// later, which is the opposite of what "everyone" meant when it was chosen.
    /// </remarks>
    private void RememberAddressing()
    {
        if (Drafting is not { } draft || _drafted is not { } at)
        {
            return;
        }

        var everyone = !draft.Narrowed || draft.Pairs.All(pair => draft.Recipients.Contains(pair.Peer));

        Addressing.Remember(at.Project, at.Conversation, everyone ? null : draft.Recipients);
    }

    /// <summary>What including or excluding a participant is called.</summary>
    internal const string IncludeTitle = "Include or exclude this agent";

    /// <summary>What Space does on an agent that has never run.</summary>
    internal const string StartFromRoomTitle = "Start this agent and include it";

    /// <summary>Includes or excludes the participant under the cursor.</summary>
    /// <returns>When the column has been redrawn.</returns>
    /// <remarks>
    /// The same act Enter on that row performs, raised through the same event, so the two routes cannot come
    /// to mean different things -- which is what `contracts/views.md` asks for when it says a pointer reaches
    /// whatever a key does.
    /// </remarks>
    private Task ToggleOne()
    {
        Room.Toggle();

        return Task.CompletedTask;
    }

    /// <summary>Sends what is written, as the preview said it would.</summary>
    /// <returns>When the send has been queued.</returns>
    /// <remarks>
    /// <b>The seat is read here rather than when the line was focused</b>, because one captured earlier can
    /// have been released. The plan is the draft's own, not recomputed: a second derivation between the preview
    /// and the send would be a second opinion about what was promised.
    /// </remarks>
    private Task SendLine()
    {
        if (_place.Title is not { } conversation || Current is not { } place)
        {
            Said = SeatWithoutProject;

            return Task.CompletedTask;
        }

        // **Words written in another conversation are not sent here unasked.** Arriving empties the box on the loop; a
        // loop too late gave that up, and the box may still hold the words of the conversation left. They are kept, and
        // are this conversation's from now on, so the next Enter sends them here.
        var here = place.Name.Value + "/" + conversation;

        // Null too: a first arrival whose emptying was given up recorded no owner. The mark on an item's words is kept, so
        // they are still sent as words, never run as a command.
        if (!string.Equals(_lineFor, here, StringComparison.Ordinal) && Line.Written.Length != 0)
        {
            _lineFor = here;
            Said = WrittenElsewhere;

            return Task.CompletedTask;
        }

        if (Drafting is not { } draft)
        {
            // Who a line goes to is read from the conversation, and until that read lands there is no plan to
            // send by. The read is asked for here, so "in a moment" is true.
            //
            // With no seat held "still being read" would be untrue: the room is built only through a seat, so
            // the read lands and still leaves no plan. Said as what it is, with the broker's reason when it gave
            // one, and the seat asked for again.
            if (Held is null)
            {
                Said = Unconnected(NotConnected);

                Queue(async token =>
                {
                    await EnsureSeatAsync(place, null, token).ConfigureAwait(false);
                    await OpenAsync(place, conversation, token).ConfigureAwait(false);
                });

                return Task.CompletedTask;
            }

            Said = NotReadYet;
            Queue(token => OpenAsync(place, conversation, token));

            return Task.CompletedTask;
        }

        // **A command still in the box at Enter is one that nothing consumed.** Completing an agent takes the
        // command and its parameter out of the text, so the ordinary path never reaches here with one; what does
        // is somebody who typed it out by hand, and they are owed either the act or the reason.
        // **An item's words are text, never a command** (SPEC.md §5.7). They were an agent's, put in the box by starting
        // the item; read as `/add inventory@test` they would choose who the person's line reaches. A command the person
        // types themselves still runs.
        var itemsWords = _itemWords is { Length: > 0 } words && Line.Written.StartsWith(words, StringComparison.Ordinal);

        // Once the box no longer starts with the item's words, it holds the person's own.
        if (!itemsWords)
        {
            _itemWords = null;
        }

        if (!itemsWords && Commands.Resolve(Line.Written) is { Command: { } command } written)
        {
            Said = Ran(command, written.Rest);

            return Task.CompletedTask;
        }

        // An empty line is not checked here. The send answers it without reaching a broker, and one sentence
        // about it in one place cannot come to disagree with itself.
        //
        // **What is sent is what is left once the addressing is taken out**, by the record of what a
        // completion wrote rather than by reading the words: nothing routes into a payload §13 tells the
        // receiver to treat as inert data.
        draft.Text = draft.Says(Line.Written);

        // **What was in the box when Enter was pressed, and nothing typed after it.** The send runs when the work queue
        // reaches it and typing goes on meanwhile, so the text is captured now.
        var pressed = Line.Written;

        Queue(async token =>
        {
            // **Enter is a key, so a person who was away is back**. The idle sweep dropped only the stream;
            // the seat is the broker's and was never released, so refusing with "not connected" would make somebody
            // press Enter twice to send once. Taken back here, in the queue, rather than trusted to `Touched` having
            // finished first.
            if (Held is null)
            {
                await EnsureSeatAsync(place, null, token).ConfigureAwait(false);
            }

            // **The draft may be from before they went.** While away the follow leaves the draft alone, because
            // there is no stream to read the conversation through. A draft built through a stream that is not the one
            // held now is read again, which rebuilds it from the conversation, keeping the narrowing and the chips.
            if (Held is not null && !ReferenceEquals(_draftedWith, Held))
            {
                await OpenAsync(place, conversation, token).ConfigureAwait(false);
            }

            if (!ReferenceEquals(Drafting, draft))
            {
                if (Drafting is not { } fresh)
                {
                    Said = NotReadYet;

                    return;
                }

                // Somebody joined or left since the preview was drawn, so the line would not go where it said. Shown,
                // not sent: who a line reaches is the one thing the preview promises.
                if (!fresh.Recipients.ToHashSet().SetEquals(draft.Recipients))
                {
                    Said = RecipientsChangedWhileAway;

                    return;
                }

                draft = fresh;
            }

            draft.Text = draft.Says(pressed);

            if (Held is not { } hold || Voice() is not { } voice)
            {
                Said = Unconnected(NotConnected);

                return;
            }

            // **The link first**, so a Request never reaches a spin-off with no link behind it. Refused, nothing is sent
            // and the words stay.
            if (_spinningOff is { } spinning
                && spinning.Project == place.Name.Value
                && spinning.Conversation == conversation
                && await SpinningOff.LinkAsync(new BrokerClient(_directory.ClientFor(place)), spinning.Parent, conversation, token)
                    .ConfigureAwait(false) is { } refused)
            {
                Said = $"Nothing was sent: {refused}";

                // Only if something else took the name since: it is an ordinary conversation now, and what is on screen says
                // so. Refused for any other reason, say its parent went, a later Enter must be refused too, or it would send
                // with no link behind it. Leaving this conversation is what ends that.
                var taken = await new BrokerClient(_directory.ClientFor(place)).ExportAsync(conversation, token).ConfigureAwait(false);

                if (taken.Exchanges.Count > 0)
                {
                    _spinningOff = null;

                    await OpenAsync(place, conversation, token).ConfigureAwait(false);
                }

                return;
            }

            // The first message says what this is. Only the draft changes, so words that reach nobody stay in the box as written.
            // An empty box stays empty, so it is refused as it always was rather than sending the line alone.
            if (_spinningOff is { } opening
                && opening.Project == place.Name.Value
                && opening.Conversation == conversation
                && !string.IsNullOrWhiteSpace(draft.Text))
            {
                draft.Text = Parley.Client.Rendering.Quoting.Opened(conversation, opening.Parent, draft.Text);
            }

            var sent = await voice.SendAsync(hold, draft, conversation, token).ConfigureAwait(false);

            Said = sent.Says;

            // Reached nobody, so nothing was started. The words stay, and Enter links it again.
            if (sent.Count == 0 && _spinningOff is { } unsent && unsent.Conversation == conversation && unsent.Project == place.Name.Value)
            {
                await SpinningOff.AbandonAsync(new BrokerClient(_directory.ClientFor(place)), unsent.Parent, conversation, token)
                    .ConfigureAwait(false);
            }

            // **Cleared only on a send that reached somebody**, decided by the count rather than by the words,
            // so a draft the cap refused is kept.
            if (sent.Count == 0)
            {
                return;
            }

            _spinningOff = null;

            // Its participants are the broker's to say from now on, and a conversation can empty again by a move.
            if (_pending is { } started && started.Project == place.Name.Value && started.Conversation == conversation)
            {
                _pending = null;
            }

            // Only what was sent leaves the box: what was typed after Enter is the start of the next thought, and is the
            // person's own, so a command in it runs.
            Line.Rewrite(now =>
            {
                _itemWords = null;

                return now.StartsWith(pressed, StringComparison.Ordinal) ? now[pressed.Length..].TrimStart() : now;
            });

            // The view's project, not the list's selection: the two are different accessors for one question, which is
            // this repository's most-repeated defect.
            await OpenAsync(place, conversation, token).ConfigureAwait(false);
        });

        return Task.CompletedTask;
    }

    /// <summary>Runs a command typed out by hand, and says what came of it.</summary>
    /// <param name="command">The command the identifier resolved to.</param>
    /// <param name="rest">What followed it.</param>
    /// <returns>The sentence to put in front of the person.</returns>
    /// <remarks>
    /// <para>
    /// <b>A <c>Draft</c> command is not sendable alone</b>, and the reason is the protocol's rather than
    /// this surface's: membership is derived (SPEC.md §5.0) and an agent joins by being party to an exchange, so
    /// <c>/add</c> with nothing to say would have to invent a Request — and every message is answered.
    /// </para>
    /// <para>
    /// The box is never cleared on this path. The command is still what somebody wrote, and a refusal that took
    /// it away would lose their words.
    /// </para>
    /// <para>
    /// The parameter type is qualified because <c>Terminal.Gui.Input.Command</c> is a different thing of the same
    /// name — the toolkit's bindable action.
    /// </para>
    /// </remarks>
    private string Ran(Parley.Client.Seating.Command command, string rest)
    {
        var given = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (Commands.Wrong(command, given.Length) is { } wrong)
        {
            return wrong;
        }

        if (command.Kind == Does.Draft && Drafting is { } draft && command.Id == Adds)
        {
            if (!AgentName.TryCreate(given[0], out var peer))
            {
                return $"{Safe.Text(given[0])} is not an agent name, so nothing was added.";
            }

            draft.Widen(peer);
            RememberAddressing();
            Line.Written = string.Empty;
            Line.Show(draft, seated: true);

            return $"{peer.Value} will get this as well. Type what you want to say.";
        }

        return $"/{command.Id} changes what is about to be sent and sends nothing of its own. "
             + "Write something to go with it.";
    }

    /// <summary>The one command this surface reads by name, because widening a draft is not a send.</summary>
    /// <remarks>
    /// Named once rather than spelled at each of its three uses. Every other command runs through the table, and
    /// this one has to be recognised before it is run: what it offers to complete, and what its completion does,
    /// are both decided before there is anything to send.
    /// </remarks>
    private const string Adds = "add";

    /// <summary>What the box is completing now, derived from what is written.</summary>
    private Completion _listing = Completion.Read(string.Empty, [], []);

    /// <summary>Redraws the preview and the completion list for what is written now.</summary>
    /// <remarks>
    /// <para>
    /// The text is read from the box rather than tracked beside it, so there is one copy of what somebody typed.
    /// Two would eventually disagree and the wrong one would be what got sent.
    /// </para>
    /// <para>
    /// <b>The list is recomputed here and never remembered</b>: deleting back into
    /// a match brings it back because nothing was dismissed. A flag saying somebody had closed it would be a
    /// cached fact that can go stale.
    /// </para>
    /// </remarks>
    private void Retyped()
    {
        _listing = Completion.Read(Line.Written, Commands.Ids, Completable(), _listing.Selected);
        Line.Offer(_listing);

        if (Drafting is not { } draft)
        {
            Line.Show(null, Held is not null);

            return;
        }

        draft.Text = draft.Says(Line.Written);
        Line.Show(draft, seated: true, Near());
    }

    /// <summary>
    /// What <c>@</c> offers, which depends on what the line is already doing.
    /// </summary>
    /// <returns>The names, in the order they are offered.</returns>
    /// <remarks>
    /// <b>Two candidate sets, because the two questions are different.</b> A bare <c>@</c> narrows the message to
    /// somebody already in the conversation, so it offers the participants and <c>all</c>. <c>/add @</c> widens it
    /// to somebody who is not, so it offers the rest of the project's roster — and offering a participant there
    /// would be an add that adds nobody.
    /// </remarks>
    private IReadOnlyList<string> Completable()
    {
        var participants = Drafting is { } draft
            ? draft.Pairs.Select(p => p.Peer.Value).ToList()
            : [];

        if (Commands.Resolve(Line.Written).Command is { Id: Adds })
        {
            return [.. Peers().Except(participants, StringComparer.Ordinal)];
        }

        return [Draft.All, .. participants];
    }

    /// <summary>The near miss to put above the plan, or null.</summary>
    /// <returns>The note.</returns>
    /// <remarks>
    /// An identifier that did not resolve is text and is sent as written, so the only defence
    /// against a typo is that it is visible before Enter rather than in somebody's inbox afterwards. Read on the loop,
    /// because a read redraws the preview from the work queue.
    /// </remarks>
    private string? Near() =>
        Commands.Resolve(Line.WrittenOnTheLoop()).NearMiss is { } nearly
            ? $"this is text, not a command — did you mean /{nearly}?"
            : null;

    /// <summary>Puts the completion list's selection into the box, and resolves it if it was an agent.</summary>
    /// <remarks>
    /// <para>
    /// <b>A chosen agent leaves the text and becomes a recipient.</b> That is what the specification means by a
    /// chip: nothing is parsed out of prose when Enter is pressed, so a semicolon in an ask is just a semicolon
    /// and §13's envelope never carries a routing directive it exists to have ignored. What shows somebody their
    /// chips is the preview's own <c>to:</c> line.
    /// </para>
    /// <para>
    /// <c>/add</c> goes with its parameter, because the command's whole purpose was to carry it. What is left in
    /// the box after a completion is always prose.
    /// </para>
    /// </remarks>
    private void Complete()
    {
        var chosen = _listing.Completes();
        var filled = _listing.Fills(Line.Written);

        if (_listing.Which == Sigil.Agent && chosen is not null && Drafting is { } draft)
        {
            var adding = Commands.Resolve(Line.Written).Command is { Id: Adds };

            if (string.Equals(chosen, Draft.All, StringComparison.Ordinal))
            {
                draft.AddressEveryone();
            }
            else if (AgentName.TryCreate(chosen, out var peer))
            {
                if (adding)
                {
                    draft.Widen(peer);
                }
                else
                {
                    draft.Narrow(peer);
                }
            }

            RememberAddressing();

            // **The name stays in the box, and only the command that carried it goes.** `/add` has done its
            // work the moment the agent is resolved, so leaving it there would be a command nothing consumed
            // at the next Enter; the chip beside it is what says who was added.
            var chip = "@" + chosen;

            filled = adding ? chip + " " : filled;

            draft.Chip(chip);
        }

        Line.Written = filled;
        Retyped();
    }


    /// <summary>What showing headers only is called.</summary>
    internal const string FoldTitle = "Fold to one line per message";

    /// <summary>What showing everything again is called.</summary>
    /// <remarks>
    /// Two labels rather than one that says "toggle": a status line is read at a glance, and a person wants
    /// to know what the key will do rather than that it has two states.
    /// </remarks>
    internal const string UnfoldTitle = "Show the messages again";

    /// <summary>The key that folds and unfolds the transcript.</summary>
    /// <remarks>
    /// Alt plus <c>f</c>, like every action's letter.
    /// </remarks>
    internal const char FoldKey = 'f';

    /// <summary>Shows headers only, or everything again.</summary>
    /// <returns>When the transcript has been redrawn.</returns>
    /// <remarks>
    /// The status line changes with it, because its own label is what says which way the key now goes.
    /// </remarks>
    private Task Fold()
    {
        Transcript.Fold();
        Relay();

        return Task.CompletedTask;
    }

    /// <summary>What copying the open conversation is called.</summary>
    internal const string CopyTitle = "Copy this conversation to the clipboard";

    /// <summary>The key that copies it.</summary>
    internal const char CopyKey = 'c';

    /// <summary>What copying the one message under the cursor is called.</summary>
    internal const string CopyMessageTitle = "Copy this message to the clipboard";

    /// <summary>The key that copies one message.</summary>
    internal const char CopyMessageKey = 'm';

    /// <summary>What is said when the cursor is not on a message, so nothing was copied.</summary>
    internal const string NoMessageHere =
        "The cursor is not on a message, so nothing was copied.";

    /// <summary>What is said when one message went.</summary>
    /// <param name="characters">How long it was.</param>
    /// <returns>The sentence.</returns>
    internal static string CopiedMessage(int characters) =>
        $"Copied the message to the clipboard ({characters} characters).";

    /// <summary>What is said when the copy went.</summary>
    /// <remarks>
    /// The size is in it because a clipboard gives no other evidence that anything happened: a
    /// person presses a key, the screen does not change, and the only way to find out whether it
    /// worked is to paste somewhere and look.
    /// </remarks>
    internal static string Copied(int characters) =>
        $"Copied the conversation to the clipboard ({characters} characters).";

    /// <summary>What is said when it did not.</summary>
    /// <remarks>
    /// Named rather than silent, and it names the way round it: a clipboard needs a tool this
    /// machine may not have (<c>xclip</c> on Linux), and over SSH it is the <em>server's</em>
    /// clipboard the toolkit can reach in any case, which is rarely the one somebody wants.
    /// </remarks>
    internal const string NotCopied =
        "This machine's clipboard could not be written to. F8 opens this conversation in the web UI, where a "
        + "browser can copy or save it.";

    /// <summary>What clearing the message line is called.</summary>
    internal const string ClearTitle = "Clear the message";

    /// <summary>What reading a message too long for the line is called.</summary>
    internal const string WholeTitle = "Show the whole message";

    /// <summary>The key that clears the message line.</summary>
    internal const char ClearKey = 'x';

    /// <summary>The key that shows a message the line could not hold.</summary>
    /// <remarks>
    /// <c>w</c>, for whole. It appears only when the message line has been cut off, so the copy key
    /// <c>m</c> is the one that is used often. Not <c>e</c>: that is edit on the roadmaps pane, in a roadmap's view
    /// and on a proposal, and this layer is live on every pane.
    /// </remarks>
    internal const char WholeKey = 'w';

    /// <summary>Every command, checked for clashes when the surface is built.</summary>
    /// <remarks>
    /// <b>A field initialiser, so a clash stops the constructor</b> and the surface is never built with a key that
    /// is named on screen and runs something else. The tool builds every table before it takes the console
    /// (<see cref="CommandTables"/>), so this is the second time this table is checked, never the first.
    /// </remarks>
    private readonly CommandManager<Shell> _commands = CommandTables.Of<Shell>();

    private readonly BrokerDirectory _directory;
    // One row by design, and fixed at one: its text is set from pool threads (a count read off the loop redraws it),
    // and a label sized to its text reads a cached size the setter clears, so a draw that met a write mid-layout threw.
    private readonly Plain _status = new() { X = 0, Y = Pos.AnchorEnd(1), Width = Dim.Fill(), Height = 1 };

    /// <summary>The menu bar, on the top row, always visible.</summary>
    /// <remarks>
    /// <b>It costs a row permanently</b>, in exchange for discoverability: the menus can be seen to exist
    /// without knowing to press anything. The row joins <see cref="HeightsLocked"/>'s arithmetic rather than
    /// being subtracted somewhere new, because a row that comes and goes resizes every region under it.
    /// </remarks>
    private readonly MenuBarView _bar;

    /// <summary>The title of the menu dropped down from the bar now, or <see langword="null"/>.</summary>
    internal string? MenuOpen => _bar.Opened;

    /// <summary>
    /// Where every outcome this surface reports is written.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The label is what makes <see cref="Said"/> a message.</b> A test that reads
    /// <see cref="Said"/> is testing a string; what a person sees is this line.
    /// </para>
    /// <para>
    /// <b>Always present rather than appearing when there is something to say.</b> A row that comes
    /// and goes resizes every region under it, which races with a read landing. One reserved row costs
    /// less than a race, and a fixed place to look costs a person nothing.
    /// </para>
    /// </remarks>
    private readonly Plain _message = new() { X = 0, Y = Pos.AnchorEnd(2), Width = Dim.Fill() };

    /// <summary>How many rows the message line is occupying.</summary>
    /// <remarks>
    /// <b>As many rows as the message needs</b>, up to <see cref="MessageDeepest"/>: a broadcast reports a
    /// count, a cause and names, and the cause is a broker's own words. The panes above are sized from this
    /// rather than from a constant.
    /// </remarks>
    private int _messageRows = 1;

    /// <summary>What is being said, before it was wrapped to the screen.</summary>
    private string _said = string.Empty;

    /// <summary>What the message line was last given, so arriving at a view draws it again only when it has something else to say.</summary>
    private string _onTheLine = string.Empty;

    private readonly List<View> _regions;
    private readonly CancellationTokenSource _reading = new();

    // Following the open transcript: the current follow, whether it has a read waiting in the queue,
    // and the warning it last put on the message line -- kept so that recovering clears its own words
    // and never somebody else's.
    private readonly Lock _followGate = new();
    private CancellationTokenSource? _following;
    private int _followQueued;
    private string? _followFailed;
    private CancellationTokenSource? _watchingMail;
    private long _lastWaitingReached;
    private int _mailQueued;
    private int _agentsQueued;
    private string? _agentsSaid;

    private bool _stacked;

    /// <summary>Whether the regions have been given a size at least once.</summary>
    private bool _arranged;
    private bool _closed;
    private ViewPlace _place = ViewPlace.Top;

    /// <summary>How the conversations list is ordered, and which kinds are in it.</summary>
    /// <remarks>
    /// View state, remembered for the session and never sent to the broker. It is a preference
    /// about looking rather than a fact about the deployment, so two people reading the same
    /// project may sort it differently without arguing.
    /// </remarks>
    private SortBy _sort = SortBy.Activity;
    private bool _showArchived;
    private bool _showAgentOnly;
    private ConversationsOmitted _omitted = ConversationsOmitted.None;

    private readonly Lock _chain = new();

    /// <summary>Guards the view tree, which two threads can reach.</summary>
    /// <remarks>
    /// <b>Not the same lock as the work chain, and not paranoia.</b> A change of view is reachable
    /// from two places: <c>OnKeyDown</c>, on the loop, and the queued handler that opens a
    /// conversation, on a pool thread. Both call <see cref="Arrange"/>, which adds and removes
    /// subviews -- and Terminal.Gui's subview list is an ordinary list. Two of them at once throws
    /// out of <c>List.CopyTo</c> with a message about array bounds, which is what a probe of
    /// sixty-four concurrent navigations produced.
    /// <para>
    /// Separate from <see cref="_chain"/> because that one is held while building the next link of
    /// the work chain, and a single lock covering both would have a queued item waiting on the
    /// loop while the loop waited on the queue.
    /// </para>
    /// </remarks>
    private readonly Lock _screen = new();
    private Task _work = Task.CompletedTask;
    private DateTimeOffset _touched = DateTimeOffset.UtcNow;

    // The hook on the application's keyboard, once there is one, so every key counts as being here; let go on dispose.
    private IDisposable? _touching;

    internal Shell(BrokerDirectory directory)
    {
        HotKeySpecifier = Plain.NoHotKey;
        ArgumentNullException.ThrowIfNull(directory);

        _directory = directory;

        Title = $"parley {BuildIdentity.Version}";
        BorderStyle = LineStyle.None;

        Projects = new ProjectsRegion();
        Agents = new AgentsRegion();
        Conversations = new ConversationsRegion();
        Roadmaps = new RoadmapsRegion();
        Plans = new PlansRegion();
        Transcript = new TranscriptRegion();

        Room = new RoomRegion();

        // **Enter on something owed reads it where it was said.** A row that points at no message does nothing
        // rather than moving the reader somewhere arbitrary, and says so.
        // **The checklist is the draft's recipients, drawn.** `@` and this column are two ways at one thing,
        // so neither may keep its own idea of who a message is going to -- the preview above the box and the
        // ticks beside it would be two answers to one question, and only one of them would be sent.
        Room.StartRequested += (_, role) => StartUnstarted(role);

        Room.Toggling += (_, peer) =>
        {
            if (Held is null)
            {
                Said = Unconnected(RoomRegion.NoSeat + ".");

                return;
            }

            if (Drafting is not { } draft)
            {
                return;
            }

            if (draft.Pairs.All(pair => pair.Peer != peer))
            {
                // **Not in the conversation yet: ticking adds, and unticking takes back.** It widens whatever is
                // addressed rather than replacing it, as `/add` does � somebody who ticks an agent from the
                // "not in it yet" list means the room and that agent, not that agent alone.
                if (draft.Recipients.Contains(peer))
                {
                    var kept = draft.Recipients.Where(addressed => addressed != peer).ToList();

                    if (draft.Narrowed)
                    {
                        draft.AddressTo(kept);
                    }
                    else
                    {
                        draft.AddressEveryone();

                        foreach (var extra in kept.Except(draft.Recipients))
                        {
                            draft.Widen(extra);
                        }
                    }
                }
                else
                {
                    draft.Widen(peer);
                }
            }
            else if (!draft.Recipients.Contains(peer))
            {
                draft.Narrow(peer);
            }
            else if (draft.Recipients.Count == 1)
            {
                // **Refused rather than allowed to empty**, because a message addressed to nobody is not a
                // state worth being in: the box would go on saying there is nobody in this conversation while
                // somebody typed into it.
                Said = RoomRegion.LastOne;

                return;
            }
            else
            {
                draft.AddressTo([.. draft.Recipients.Where(addressed => addressed != peer)]);
            }

            Room.Address(draft.Recipients);
            RememberAddressing();

            // Guarded for the reason the seat's own setter is: this is wired before the line exists, and the
            // compiler cannot see that nothing raises it until somebody presses a key.
            Line?.Show(draft, seated: true, Near());
        };

        // **Enter on an agent is somebody about to write**, so it puts them in the box with the ticks as they were.
        // Space is the tick.
        Room.Choosing += (_, _) =>
        {
            if (Line is not null)
            {
                Focus(Panes.ToList().IndexOf(Line));
            }
        };

        Room.Reading += (_, item) => ListQuestions(item);
        Line = new LineRegion();
        Configuration = new ConfigurationRegion();

        // Every region, because this is the list the arrangement hides from. `LeavingTheRoomTests` asks the regions
        // themselves rather than this list.
        _regions = [Projects, Agents, Conversations, Roadmaps, Plans, Transcript, Room, Line, Configuration];

        // **The record of which pane has focus follows focus, however it moved**, because every re-arrangement
        // re-applies the record and the mail poll re-arranges every few seconds. The shell's own `Focus` raises this
        // too and finds the record already right.
        foreach (var region in new View[] { Projects, Agents, Conversations, Roadmaps, Plans, Transcript, Room, Line, Configuration })
        {
            region.HasFocusChanged += (sender, _) => Followed(sender as View);
        }

        // Choosing and opening are things a person did, whether by key or by pointer, so both
        // count as being here. A mouse-only session would otherwise be swept mid-use.
        Projects.Chose += (_, _) => Touched();
        Conversations.Opened += (_, _) => Touched();
        Roadmaps.Opened += (_, _) => Touched();
        Plans.Opened += (_, _) => Touched();
        Plans.Opened += (_, summary) => OpenPlan(summary.Id);

        // A proposal chosen in the list opens in its own view, the same one a conversation opens it in.
        Roadmaps.Opened += (_, proposal) => ReviewProposal(proposal);

        Projects.Chose += (_, project) => Queue(token => SelectAsync(project, token));

        // **Opening a conversation is a change of view as well as a read.** Both halves are queued
        // together so a test awaiting Settled sees a finished screen rather than a half-drawn one.
        Conversations.Opened += (_, conversation) => Queue(async token =>
        {
            // **The project the view is about, not whichever the projects list is on.** They are
            // the same until the projects list is off screen, which is exactly when this runs: a
            // conversation is opened from inside a project, and the list that chose that project
            // was taken off the screen to make room for it. Reading the list here made this depend
            // on a region nobody is looking at.
            var project = Current;

            if (project is null)
            {
                return;
            }

            // **Going there reads it, so this does not read it first**: two reads on one keystroke is one
            // wasted export and two chances for them to disagree. So the place has to name the conversation,
            // from whichever view it is opened.
            await GoAsync(_place.Viewing switch
            {
                Viewing.Project => _place.Into(conversation.Id),
                Viewing.Conversation => _place.Back().Into(conversation.Id),
                _ => ViewPlace.Into(project.Name).Into(conversation.Id),
            }).ConfigureAwait(false);
        });

        // A bar rather than a line in the terminal's own colours, and the one place this surface
        // paints a background of its own. It is the only thing on screen that is always there, and
        // what it says -- where you are, how to leave, what this region can do -- is what somebody
        // who is lost reads. A conventional bar is found without being looked for.
        _status.SetScheme(Colours.StatusBar());

        // No scheme of its own, deliberately. The bar paints a background because it is
        // furniture that must be found without being looked for; a message is one sentence in
        // the terminal's own colours, and Colours' rule is that every colour is derived from a
        // word already on the line -- which a message line, being anything at all, has not got.

        // One row until something is said that needs more, and the height is given outright rather
        // than left to the label: `Show` wraps the text itself, so the rows are counted rather than
        // guessed at, and the panes above are sized from the same number.
        _message.Height = 1;

        // Every region joins the tree here and none ever leaves it. ArrangeLocked carries why:
        // reparenting on a change of view races the main loop's own walk of this list.
        // Painted like the status line, because it is the same kind of thing: furniture that has to be
        // found without being looked for. The two together bracket the screen.
        _bar = new MenuBarView(() => MenuRow.Menus(Bar()), RunFromMenu) { X = 0, Y = 0, Width = Dim.Fill(), Height = BarRows };
        _bar.SetScheme(Colours.StatusBar());

        Add(_bar);
        Add(_message);
        Add(_status);
        Add(Projects);
        Add(Agents);
        Add(Conversations);
        Add(Roadmaps);
        Add(Plans);
        Add(Transcript);
        Add(Room);
        Add(Line);
        Add(Configuration);

        // Enter in the box sends, and the preview follows what is written. Subscribed here rather than in the
        // region, which knows nothing about seats or brokers.
        Line.Show(null, seated: false);
        Line.Sending += (_, _) => _ = SendLine();

        // Heights alone, for the message line's reason: this fires on a keystroke, and a rearrangement ends by
        // taking focus away from the box somebody is typing in.
        Line.Resized += (_, _) =>
        {
            lock (_screen)
            {
                HeightsLocked();
            }
        };

        Line.Typing += (_, _) => Retyped();

        Lay(Threshold);
        Focus(0);
    }

    /// <summary>The projects region.</summary>
    internal ProjectsRegion Projects { get; }

    /// <summary>The agents region.</summary>
    internal AgentsRegion Agents { get; }

    /// <summary>The conversations region.</summary>
    internal ConversationsRegion Conversations { get; }

    /// <summary>The roadmaps agents have proposed, which joins the project view while any is waiting.</summary>
    internal RoadmapsRegion Roadmaps { get; }

    /// <summary>The roadmaps a person has confirmed, which joins the project view above the conversations while any exists.</summary>
    internal PlansRegion Plans { get; }

    /// <summary>The transcript region.</summary>
    internal TranscriptRegion Transcript { get; }

    /// <summary>The conversation's narrow column: who is here, and what is owed.</summary>
    internal RoomRegion Room { get; }

    /// <summary>The one line a person speaks from.</summary>
    internal LineRegion Line { get; }

    /// <summary>One project's settings, each with what it means.</summary>
    internal ConfigurationRegion Configuration { get; }

    /// <summary>What is written and not yet sent, or null when there is no seat to send it under.</summary>
    /// <remarks>
    /// Rebuilt whenever the room is filled, so its recipients follow the conversation's participants. Held rather
    /// than rebuilt per keystroke because the narrowing and the chips are the person's and have to persist.
    /// </remarks>
    internal Draft? Drafting { get; private set; }

    /// <summary>Which pane of the current view has focus.</summary>
    internal int FocusedRegion { get; private set; }

    /// <summary>The pane that has focus, among the panes of a view.</summary>
    /// <param name="panes">The panes.</param>
    /// <returns>The pane; the last one while a view with fewer panes is on its way in and has not been given its own focus yet.</returns>
    private View FocusedOf(IReadOnlyList<View> panes) => panes[Math.Min(FocusedRegion, panes.Count - 1)];

    /// <summary>Which of the three views the person is on, and what it is about.</summary>
    internal ViewPlace Place => _place;

    /// <summary>
    /// The panes of the view currently open.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One view at a time.</b> The region objects are kept for the life of the shell — a selection, a
    /// scroll position and a test's reference to a region all survive — and only the ones belonging to
    /// the current view are on screen. Tab moves between them.
    /// </para>
    /// </remarks>
    internal IReadOnlyList<View> Panes => _place.Viewing switch
    {
        // The roadmaps pane is there only while something is proposed, and last, so Tab still goes agents, conversations.
        Viewing.Project =>
        [
            Agents,
            .. Plans.Roadmaps.Count > 0 ? new View[] { Plans } : [],
            Conversations,
            .. Roadmaps.Proposals.Count > 0 ? new View[] { Roadmaps } : [],
        ],
        // The room is a narrow column beside the transcript, with the line under it.
        Viewing.Conversation => [Room, Transcript, Line],
        Viewing.Configuration => [Configuration],
        _ => [Projects],
    };

    /// <summary>Whether the regions are stacked as tabs rather than laid side by side.</summary>
    internal bool Stacked => _stacked;

    /// <summary>What the status line says.</summary>
    internal string Status => _status.Text;

    /// <summary>
    /// Every read a keystroke started, so a caller can wait for the screen to be true.
    /// </summary>
    /// <remarks>
    /// A key press is synchronous and the read it causes is not. Production does not care — the
    /// region redraws when the read returns — but a test that asserted on the screen immediately
    /// after pressing Enter would be asserting on the screen before the answer arrived, and would
    /// pass or fail by timing. Awaiting this is what makes a driven journey deterministic.
    /// </remarks>
    internal Task Settled
    {
        get
        {
            lock (_chain)
            {
                return _work;
            }
        }
    }

    /// <summary>How long a read started by a keystroke may take before it is abandoned.</summary>
    /// <remarks>
    /// Only relevant to the token this hands its own reads. A broker that never answers is already
    /// contained by <see cref="BrokerDirectory.ReadAsync{T}"/>; this exists so a surface being torn
    /// down does not wait on one.
    /// </remarks>
    internal CancellationToken Reading => _reading.Token;

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>This is what makes the layout answer to the terminal</b>: every change of width reaches
    /// <see cref="Lay"/>.
    /// </para>
    /// <para>
    /// Re-entrancy is not a hazard here: <see cref="Lay"/> reparents views, which changes frames,
    /// which arrives back here — and finds the arrangement already the one being asked for, so it
    /// returns without touching anything.
    /// </para>
    /// </remarks>
    protected override void OnFrameChanged(in Rectangle frame)
    {
        base.OnFrameChanged(in frame);

        if (frame.Width > 0)
        {
            Lay(frame.Width);
        }
    }

    /// <summary>Arranges the regions for a width.</summary>
    /// <param name="width">How wide the screen is.</param>
    /// <remarks>
    /// <para>
    /// The four views are shown and hidden rather than rebuilt, so a selection, a scroll position
    /// and a test's reference to a region all survive a resize. Rebuilding them would lose the
    /// person's place every time somebody dragged a window edge.
    /// </para>
    /// <para>
    /// <b>"Has this been arranged yet" is a flag</b> (<c>_arranged</c>), because every region joins the
    /// tree in the constructor and the subview count says nothing about whether sizes were given.
    /// </para>
    /// </remarks>
    internal void Lay(int width)
    {
        var stacked = width < Threshold;

        if (stacked == _stacked && _arranged)
        {
            // The panes stay; the status line does not. Which rung of it fits is a question about the width,
            // so every resize chooses it again.
            lock (_screen)
            {
                DescribeLocked();
            }

            return;
        }

        _stacked = stacked;
        Arrange();
    }

    /// <summary>Rebuilds the current view's panes whatever the width has done.</summary>
    /// <remarks>
    /// Split out from <see cref="Lay"/> because that one returns early when the arrangement has not
    /// changed, which is right for a resize and wrong for a change of view: the panes are different
    /// even though the width is the same.
    /// </remarks>
    private void Relay() => Arrange();

    /// <summary>Puts the current view's panes on screen and takes the others off.</summary>
    private void Arrange()
    {
        lock (_screen)
        {
            ArrangeLocked();
        }
    }

    /// <summary>
    /// Arranges, with the screen already held.
    /// </summary>
    /// <remarks>
    /// <b>The regions are added once and never reparented.</b> Mutating the subview list races the main
    /// loop, which walks it during layout, and <see cref="_screen"/> does not stop the toolkit. This
    /// is reachable from a pool thread (opening a conversation queues a read that calls <c>GoAsync</c>).
    /// <para>
    /// Visibility does the whole job: the tree is fixed from the constructor, so there is nothing for
    /// a draw to trip over, and only the current view's panes are <c>Visible</c>.
    /// </para>
    /// </remarks>
    private void ArrangeLocked()
    {
        var stacked = _stacked;

        // **Only the current view's panes go on screen.** The other regions are kept alive rather
        // than rebuilt, so a selection, a scroll position and a test's reference to one all survive
        // a walk into a project and back out.
        var panes = Panes;

        foreach (var pane in _regions)
        {
            pane.Visible = panes.Contains(pane);
        }

        if (panes.Count == 1)
        {
            var only = panes[0];

            only.X = 0;
            only.Y = BarRows;
            only.Width = Dim.Fill();
            only.Height = Dim.Fill(1 + _messageRows);
        }
        else if (stacked)
        {
            // Narrow: one pane at a time, and the status line says which of how many.
            //
            // No tab strip: titles across a forty-column terminal do not fit and the toolkit's strip cuts
            // them silently. Each pane fills the space, its own frame carries its title in full, and the
            // status line carries the rest.
            foreach (var pane in panes)
            {
                pane.X = 0;
                pane.Y = BarRows;
                pane.Width = Dim.Fill();
                pane.Height = Dim.Fill(1 + _messageRows);
            }
        }
        else
        {
            // Two panes, side by side. Agents on the left because the question a project view
            // answers first is who is in it; conversations wider because they carry identifiers and
            // timestamps rather than short names.
            //
            // **The room's own column is narrower than that**, and by a fixed width rather than a share:
            // it holds names and short clauses whatever the terminal is, while the transcript holds
            // whatever a peer wrote and wants every column it can have. A share would widen the one that
            // does not need it in step with the one that does.
            panes[0].X = 0;
            panes[0].Y = BarRows;
            panes[0].Width = _place.Viewing == Viewing.Conversation
                ? Dim.Absolute(Narrow)
                : Dim.Percent(40);

            panes[1].X = Pos.Right(panes[0]);
            panes[1].Y = BarRows;
            panes[1].Width = Dim.Fill();

            // **The third pane is the line, under the transcript rather than beside it.** A conversation is a
            // room: the narrow column on the left, and on the right the transcript with one line to speak from
            // across the bottom of it. The line takes the rows it needs and the transcript takes the rest,
            // which is the arrangement the owner described -- Claude Code, in a layout.
            if (panes.Count > 2 && _place.Viewing == Viewing.Project)
            {
                // **By name, because the extra panes come and go.** The agents are on the left with the proposals under them:
                // those are what the project is waiting on from a person. The confirmed roadmaps are on the right above the
                // conversations, which are what they come out of.
                Agents.X = 0;
                Agents.Width = Dim.Percent(40);

                Roadmaps.X = 0;
                Roadmaps.Y = Pos.Bottom(Agents);
                Roadmaps.Width = Dim.Percent(40);

                Plans.X = Pos.Right(Agents);
                Plans.Y = BarRows;
                Plans.Width = Dim.Fill();

                Conversations.X = Pos.Right(Agents);
                Conversations.Y = panes.Contains(Plans) ? Pos.Bottom(Plans) : BarRows;
                Conversations.Width = Dim.Fill();
            }
            else if (panes.Count > 2)
            {
                panes[2].X = Pos.Right(panes[0]);
                panes[2].Y = Pos.Bottom(panes[1]);
                panes[2].Width = Dim.Fill();
            }
        }

        HeightsLocked();

        _arranged = true;

        Focus(FocusedRegion);
    }

    /// <summary>
    /// Gives each pane on screen its height, with the screen already held.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One place, because two callers need it and one of them must not arrange.</b> The message line changes
    /// heights when it grows, and a full rearrangement ends by taking focus — which a message arriving while
    /// somebody types in a dialog must never do. So it asks for heights alone, and this is what it asks.
    /// </para>
    /// <para>
    /// The room's line pane is not <c>Fill</c>, so a single expression over every pane would flatten the
    /// arrangement whenever the message grows.
    /// </para>
    /// </remarks>
    private void HeightsLocked()
    {
        var panes = Panes;
        var below = 1 + _messageRows;

        // The bar is above rather than below, so it is taken off the height and not added to `below`.
        var usable = (Viewport.Height > 0 ? Viewport.Height : 24) - BarRows;

        if (panes.Count > 2 && !_stacked && _place.Viewing == Viewing.Project)
        {
            // As many rows as there are entries and the frame, never more than a third of the screen and never so few that a
            // pane cannot show one.
            var proposed = panes.Contains(Roadmaps) ? Math.Clamp(Roadmaps.Proposals.Count + 2, 4, Math.Max(4, usable / 3)) : 0;
            var plans = panes.Contains(Plans) ? Math.Clamp(Plans.Roadmaps.Count + 2, 4, Math.Max(4, usable / 3)) : 0;

            Agents.Height = Dim.Fill(below + proposed);
            Roadmaps.Height = Dim.Absolute(proposed);
            Plans.Height = Dim.Absolute(plans);
            Conversations.Height = Dim.Fill(below);

            return;
        }

        if (panes.Count > 2 && !_stacked)
        {
            // **What the box asks for, until the transcript is down to its floor**, because the box is where
            // an eight-thousand-character request is written.
            var rows = Math.Clamp(
                Line.Rows,
                LineRegion.LeastRows,
                Math.Max(LineRegion.LeastRows, usable - below - LineRegion.TranscriptFloor));

            panes[0].Height = Dim.Fill(below);
            panes[1].Height = Dim.Fill(below + rows);
            panes[2].Height = Dim.Absolute(rows);

            return;
        }

        foreach (var pane in panes)
        {
            pane.Height = Dim.Fill(below);
        }
    }

    /// <summary>How wide the room's own column is, in columns.</summary>
    /// <remarks>
    /// Wide enough for an agent name and the clause beside it -- "billing@thismachine -- waiting on you" is
    /// what this column exists to say -- and no wider, because everything it does not take belongs to the
    /// transcript. Below the stacking threshold the panes stack and this does not apply.
    /// </remarks>
    internal const int Narrow = 34;

    /// <summary>Moves focus to a region and says so.</summary>
    /// <param name="at">Which region, counted from the projects.</param>
    internal void Focus(int at)
    {
        lock (_screen)
        {
            FocusLocked(at);
        }
    }

    /// <summary>Moves focus, with the screen already held.</summary>
    /// <param name="at">Which pane.</param>
    private void FocusLocked(int at)
    {
        var panes = Panes;

        FocusedRegion = ((at % panes.Count) + panes.Count) % panes.Count;

        var region = panes[FocusedRegion];

        // Narrow, two panes become one at a time. With one pane there is nothing to hide, and
        // hiding it would leave an empty screen.
        if (_stacked && panes.Count > 1)
        {
            foreach (var other in panes)
            {
                other.Visible = ReferenceEquals(other, region);
            }
        }

        region.SetFocus();

        DescribeLocked();
    }

    /// <summary>Records a pane that has just gained focus by any route, without moving focus anywhere.</summary>
    /// <param name="region">The pane whose focus changed.</param>
    /// <remarks>
    /// Only a pane of the current view that now has focus is recorded, and only when the record is wrong, so the shell's
    /// own <see cref="Focus"/> — which raises this from inside its lock — changes nothing a second time.
    /// </remarks>
    private void Followed(View? region)
    {
        if (region is not { HasFocus: true })
        {
            return;
        }

        var at = Panes.ToList().IndexOf(region);

        if (at < 0 || at == FocusedRegion)
        {
            return;
        }

        lock (_screen)
        {
            FocusedRegion = at;
            DescribeLocked();
        }
    }

    /// <summary>Writes the status line for wherever the surface is now.</summary>
    /// <remarks>
    /// <b>Split out of <see cref="FocusLocked"/> so that redrawing the line does not move focus.</b>
    /// The captions on it change with the message — clearing is offered only while there is
    /// something to clear — and a message arriving while a dialog is open must not call <c>SetFocus</c>
    /// on a region behind that dialog.
    /// </remarks>
    private void DescribeLocked()
    {
        var panes = Panes;
        var region = FocusedOf(panes);

        _bar.Show(BarTitles());

        // Stacked, the line says which of how many as well as which. A person who has pulled their
        // window in can otherwise see no evidence that the surface has four regions at all, which
        // reads as three of them having been lost to the resize. Naming the other three outright
        // does not fit in forty columns, and a status line clipped mid-word would be the same
        // silent truncation this layout exists to avoid.
        var actions = Actions();

        var focus = _stacked && panes.Count > 1
            ? $"{FocusPrefix}{NameOf(region)} ({FocusedRegion + 1}/{panes.Count}, Tab)"
            : FocusPrefix + NameOf(region);

        // Where in the deployment, not only which pane: one project's agents look exactly like another's.
        // **Made inert, because neither of these names is this program's.** A project name comes
        // from a manifest somebody may not have written, and a conversation identifier is chosen by
        // an agent (SPEC.md 5.0) -- so an escape sequence in one reaches the one line that is on
        // every screen. A probe put `alpha<ESC>[2Jwiped` in an identifier and the status line
        // carried it through: that clears the operator's terminal, from a peer, by naming a
        // conversation.
        var placed = _place.Viewing == Viewing.Projects
            ? focus
            : $"{Safe.Text(_place.Title)} / {focus}";

        // **The ways out are written next to where you are**, and the menu holds both, so neither is
        // ever only a key.
        var back = BackLabel is { } label ? "  " + label : string.Empty;
        var quit = "  " + QuitLabel;

        // **The message's own two actions, beside the ways out rather than among a region's.**
        // Clearing what was last said is not something the conversations list does; it is
        // something the surface does, and it is offered only while there is something to clear so
        // that the line never advertises an action that would do nothing.
        var about = string.Concat(Messaging().Select(action => "  " + Caption(action)));

        var listed = actions.Count == 0
            ? string.Empty
            : "  " + string.Join("  ", actions.Select(Caption));

        // **The `?` actions key is not advertised on any rung.** The menu bar is always on screen and
        // reached with the mouse or F10. The key itself works: it is Help > Keys.
        var room = Viewport.Width > 0 ? Viewport.Width : Threshold;

        // **Listed in full when they fit, and left to the menu bar when they do not**, and then further
        // down a ladder that ends holding the thing that matters most: which pane has focus. A status
        // line clipped by the toolkit at whatever column the terminal ends at is the silent truncation
        // the narrow layout exists to avoid, arrived at from the other direction.
        //
        // Dropping back and quit late is deliberate rather than reluctant. The menu bar holds both, so
        // the short form is not a screen with no way out -- it is the same way out, one menu away.
        // The message's actions sit between the ways out and the region's own, and drop off the
        // ladder before either -- the menu holds them, and unlike Escape they are about something
        // that is already on the screen in front of the person.
        //
        // **The build, on the widest rung and nowhere below it.** Last on the line and first to go, because on a
        // narrow terminal the focus matters more; the actions menu lists it for that case, and the window title
        // carries it whatever the width.
        var build = "  " + VersionLabel;

        // **What is waiting outranks everything on this line but where you are.** It survives every rung the
        // focus survives: it is the one thing here that is about the person rather than about the screen.
        var mail = Mail is { Certain: true, Waiting: > 0 } held
            ? $"  {held.Waiting} waiting"
            : string.Empty;

        // **Roadmaps proposed, with the key that opens them**: it is what a person acts on. Beside the mail because
        // it is the same kind of thing.
        if (Proposals is > 0 and var proposed)
        {
            mail += $"  {proposed} roadmap{(proposed == 1 ? string.Empty : "s")} proposed ({ProposalsKey})";
        }

        // **File problems waiting, with the key that opens them**, for the same reason: a sweep found something only the
        // person decides about (SPEC.md §9.5), and nothing else on the screen would say so.
        if (FileProblems is > 0)
        {
            mail += $"  {Parley.Client.Files.FileProblemSaid.Says(FileProblems)} ({FileProblemsKey})";
        }

        // Beside every rung that still names the ways out, not only the widest: on the projects view the actions alone are
        // wider than two hundred columns.
        _status.Text = Fits(
            room,
            placed + mail + back + quit + about + listed + build,
            placed + mail + back + quit + about + listed,
            placed + mail + back + quit + about + build,
            placed + mail + back + quit + about,
            placed + mail + back + quit + build,
            placed + mail + back + quit,
            placed + mail,
            focus + mail,
            focus);
    }

    /// <summary>What can be done about the message line right now.</summary>
    /// <returns>The actions, which is none when nothing has been said.</returns>
    /// <remarks>
    /// <b>Global rather than a region's.</b> <see cref="Actions"/> answers for the pane that has
    /// focus, and clearing what the surface last said belongs to no pane — it was reported by the
    /// surface and it is occupying the surface's rows. Offered only while there is something to
    /// act on, so the status line never names a key that would do nothing.
    /// </remarks>
    internal IReadOnlyList<RegionAction> Messaging() => From(KeyContext.MessageLine);

    /// <summary>The first of several status lines that fits, or the shortest when none does.</summary>
    /// <param name="room">How many columns there are.</param>
    /// <param name="candidates">The lines, longest and most informative first.</param>
    /// <returns>The one to draw.</returns>
    /// <remarks>
    /// Falling back to the last rather than to the empty string: a terminal narrower than
    /// <c>Focus: Conversations</c> is one where something has to be cut, and cutting to nothing
    /// would leave a person with no evidence the status line exists at all.
    /// </remarks>
    private static string Fits(int room, params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (candidate.Length <= room)
            {
                return candidate;
            }
        }

        return candidates[^1];
    }

    /// <summary>Leaves the surface.</summary>
    /// <remarks>
    /// <para>
    /// Asks nothing first. Every destructive act on this surface is already behind a description
    /// and a name typed back, so there is nothing unsaved here to lose — and a seat is released by
    /// leaving rather than in spite of it: <c>SeatBook</c> is disposed on the way out, which ends
    /// the attach streams, which is how §4.0 says a broker learns somebody has gone.
    /// </para>
    /// <para>
    /// A dialog open on top of this one takes the key first and closes itself with it, so this is
    /// only ever reached from a view.
    /// </para>
    /// </remarks>
    internal void Quit() => App?.RequestStop();

    /// <summary>How going back is named on the status line and in the menu, or null at the top.</summary>
    /// <remarks>
    /// It names where it leads rather than only that it goes back. A person who has walked
    /// projects to a project to a conversation cannot otherwise tell one step out from all the way
    /// out, and the two are different keystrokes away from what they were reading.
    /// </remarks>
    internal string? BackLabel =>
        _place.CanGoBack ? $"{BackStroke}: back to {Safe.Text(_place.Back().Title)}" : null;

    /// <summary>How one action is written wherever it is offered.</summary>
    /// <param name="action">The action.</param>
    /// <returns>Its key and its label.</returns>
    /// <remarks>
    /// One function so the status line and the menu cannot write it two ways — the menu matches
    /// the entry the person chose back against the action by this string, so two spellings would
    /// be a menu whose entries silently do nothing.
    /// </remarks>
    private static string Caption(RegionAction action) => $"{action.Stroke}: {action.Label}";

    /// <summary>How the menu names an action, which is with what it costs.</summary>
    /// <param name="action">The action.</param>
    /// <returns>The entry.</returns>
    /// <remarks>
    /// The menu has the width for it and the status line does not — see <see cref="RegionAction"/>.
    /// An em dash rather than brackets, because these read as sentences: "Ask a question — opens an
    /// exchange they must answer".
    /// </remarks>
    private static string Detailed(RegionAction action) =>
        action.Costs is { Length: > 0 } costs
            ? $"{Caption(action)} — {costs}"
            : Caption(action);

    /// <summary>Moves focus to the next pane, or the previous one.</summary>
    /// <param name="forwards">Whether to go forwards.</param>
    internal void Move(bool forwards) => Focus(FocusedRegion + (forwards ? 1 : -1));

    /// <summary>Opens whatever is selected, one level in.</summary>
    /// <returns>When the view has been opened and its reads started.</returns>
    /// <remarks>
    /// Chosen from the pane that shows the thing: a project from the projects view, a conversation
    /// from the project view. A transcript has nothing below it, so this does nothing there rather
    /// than inventing a fourth level.
    /// </remarks>
    internal Task OpenAsync() => _place.Viewing switch
    {
        Viewing.Projects when Projects.Selected is { } project => GoAsync(ViewPlace.Into(project.Name)),
        Viewing.Project when Conversations.Selected is { } conversation =>
            GoAsync(_place.Into(conversation.Id)),
        _ => Task.CompletedTask,
    };

    /// <summary>Goes back one level.</summary>
    /// <returns>When the view has been changed.</returns>
    /// <remarks>
    /// <b>Back keeps the place rather than the level.</b> Coming out of a conversation lands on the
    /// project it was in with that conversation still highlighted, because each region keeps its
    /// selection by name across a redraw. Reading three conversations in turn should cost three
    /// keystrokes, not three descents from the top.
    /// </remarks>
    internal Task BackAsync()
    {
        // **A filter is cleared before anything is left**: Esc on a list showing only one
        // agent's conversations shows every agent's again, which is what the note under the list promises. Going back a view
        // with the filter still set would bring somebody back to a list quietly missing most of its rows.
        if (ConversationsOf is not null)
        {
            ConversationsOf = null;

            Queue(token => Current is { } project ? SelectAsync(project, token) : Task.CompletedTask);

            return Settled;
        }

        if (!_place.CanGoBack)
        {
            return Task.CompletedTask;
        }

        // **A line being written is not thrown away by one stray key.** Asked first, with the safe answer first; the
        // words stay in the box when they keep writing.
        if (_place.Viewing == Viewing.Conversation && !string.IsNullOrWhiteSpace(Line.Written) && App is { } app)
        {
            var asking = Prompting.Choose(DiscardTitle, DiscardDescription, [KeepWriting, Discard]);
            var token = Prompting.Open(app, asking);

            asking.Done += (_, chosen) =>
            {
                Prompting.Close(app, token);

                if (chosen == Discard)
                {
                    // Thrown away as the question says, so the words cannot follow the person into the next conversation.
                    Line.Written = string.Empty;
                    Queue(_ => GoAsync(_place.Back()));
                }
            };

            return Task.CompletedTask;
        }

        return GoAsync(_place.Back());
    }

    /// <summary>The title of the question asked before leaving a conversation with a line in the box.</summary>
    internal const string DiscardTitle = "Leave this conversation?";

    /// <summary>What the question says is at stake.</summary>
    private const string DiscardDescription = "The box holds a line you have not sent. Leaving throws it away.";

    /// <summary>The answer that stays, and keeps the line.</summary>
    internal const string KeepWriting = "Keep writing";

    /// <summary>The answer that leaves, and throws the line away.</summary>
    internal const string Discard = "Leave and discard the line";

    /// <summary>The agent the conversations list is filtered to, or null when no agent is picked.</summary>
    internal AgentName? ConversationsOf { get; private set; }

    /// <summary>Shows only the conversations one agent is part of, in the project on screen.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>When the list has been redrawn.</returns>
    /// <remarks>
    /// The broker is asked for that agent's conversations. Narrowing the page already read would miss the ones on later
    /// pages, and would count what is left out of the whole project beside one agent's list.
    /// </remarks>
    private Task ShowConversationsOf(AgentName agent)
    {
        ConversationsOf = agent;

        Queue(async token =>
        {
            if (Current is { } project)
            {
                await SelectAsync(project, token).ConfigureAwait(false);
            }

            Focus(Panes.ToList().IndexOf(Conversations));
        });

        return Settled;
    }

    /// <summary>The project and conversation the box was last opened in, or null before any.</summary>
    private string? _lineFor;

    /// <summary>The item's words the box was filled with in that conversation, or null when it was not.</summary>
    private string? _itemWords;

    /// <summary>The project the roadmap and proposal panes were last drawn for, or null before any.</summary>
    private string? _panesFor;

    /// <summary>Moves to a view and lays it out.</summary>
    /// <param name="place">Where to go.</param>
    /// <returns>When the view is on screen.</returns>
    /// <remarks>
    /// Internal rather than private so a test can put the surface on a view without first building
    /// a deployment to navigate through. One test still walks in the way a person does -- select,
    /// Enter -- because a suite that only ever arrived by this route could not tell that the route a
    /// person takes had stopped working.
    /// </remarks>
    internal async Task GoAsync(ViewPlace place)
    {
        lock (_screen)
        {
            _place = place;
        }

        Touched();

        // Relaid unconditionally: the panes have changed even though the width has not, so Lay's
        // usual early return -- same arrangement, already built -- would leave the previous view on
        // screen while the status line said otherwise.
        Relay();

        // **A conversation opens on its transcript, not on the room beside it.** The room is context; the
        // transcript is what somebody opened a conversation to read, and it is where every action on this
        // view already lived. Focusing the left column because it is drawn first would put the cursor on
        // the furniture.
        Focus(Opening(place));

        // What stands on the message line while nothing is said belongs to a project's view.
        if (OnTheLine != _onTheLine)
        {
            Show();
        }

        NotStartedAnyMore(place.Viewing == Viewing.Conversation && place.Title is { } arriving && Current is { } within
            ? within.Name.Value + "/" + arriving
            : null);

        // **Arriving at a conversation reads it**, so the view is never on a conversation it has not read.
        //
        // **Awaited rather than queued**: every caller is already on the work queue, so a queued read would sit
        // behind the item that asked for it and `Settled` would not include it.
        if (place.Viewing == Viewing.Conversation && place.Title is { } conversation && Current is { } project)
        {
            // **A line belongs to the conversation it was written in.** Arriving at another, by whatever route the person
            // left the first (Escape asks; F3 and the rest do not), carries nothing, so the next Enter cannot send words
            // meant for one agent to another. Coming back to the same conversation keeps them.
            // Keyed by project as well: `rm1-1` is a conversation in every project with a roadmap.
            var lineFor = project.Name.Value + "/" + conversation;

            if (!string.Equals(_lineFor, lineFor, StringComparison.Ordinal))
            {
                // Owned in the same turn of the loop that empties it: a loop too late gives the emptying up, and the box
                // then still belongs to the conversation left, which Enter says rather than sends (SendLine).
                Line.Rewrite(_ =>
                {
                    _lineFor = lineFor;
                    _itemWords = null;

                    return string.Empty;
                });
            }

            await OpenAsync(project, conversation, Reading).ConfigureAwait(false);

            // **Opening a conversation takes delivery**: reading a Request counts as having picked it up. Everything
            // waiting is taken, not only this conversation's, because the broker's inbox has no narrower drain.
            await CollectOnArrivalAsync(Reading).ConfigureAwait(false);
        }

        // **Arriving at a project reads it too**, so a conversation made meanwhile is listed.
        if (place.Viewing == Viewing.Project && Current is { } here)
        {
            await SelectAsync(here, Reading).ConfigureAwait(false);
        }

        // The same rule for settings: the view is never on screen showing values it has not read.
        if (place.Viewing == Viewing.Configuration)
        {
            await ReadConfigurationAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Forgets a conversation that was named and never spoken in, once the person has gone anywhere else.</summary>
    /// <param name="arriving">The project and conversation now on screen, or null when no conversation is.</param>
    /// <remarks>
    /// Any view counts, not only another conversation: Escape goes to the project, and what was armed there would otherwise
    /// link whatever later takes the name to a parent the person left behind, and hand it the recipient they discarded. What
    /// was written for a spin-off goes with it, because coming back it could only be sent with no link behind it.
    /// </remarks>
    private void NotStartedAnyMore(string? arriving)
    {
        if (_spinningOff is { } spinning && spinning.Project + "/" + spinning.Conversation != arriving)
        {
            _spinningOff = null;

            if (string.Equals(_lineFor, spinning.Project + "/" + spinning.Conversation, StringComparison.Ordinal))
            {
                Line.Rewrite(_ =>
                {
                    _lineFor = null;
                    _itemWords = null;

                    return string.Empty;
                });
            }
        }

        if (_pending is { } waiting && waiting.Project + "/" + waiting.Conversation != arriving)
        {
            _pending = null;

            // Who was ticked for it goes too, or a later conversation under the name would start with them ticked.
            if (_drafted == (waiting.Project, waiting.Conversation))
            {
                _drafted = null;
            }
        }
    }

    /// <summary>Takes delivery on arriving at a conversation, when this terminal is connected as the person.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>When it has been taken, or there was nothing to take.</returns>
    /// <remarks>
    /// Quiet, always: a message line sentence on every conversation opened is noise that costs the status line its actions.
    /// Collecting does not change the count, which is what waits on the person's answer, not what was collected. A broker
    /// that cannot be reached is left to the other reads to say, for the reason a failed follow keeps the transcript and
    /// says so once: this is not what the person asked for.
    /// </remarks>
    private async Task CollectOnArrivalAsync(CancellationToken cancellationToken)
    {
        if (Held is not { } hold || Voice() is not { } voice)
        {
            return;
        }

        try
        {
            await voice.TakeDeliveryAsync(hold, cancellationToken).ConfigureAwait(false);
        }
        catch (Grpc.Core.RpcException)
        {
            // Left to the reads that already say when the broker is not answering.
        }
    }

    /// <summary>What the menu calls the way into a project's settings.</summary>
    internal const string ConfigurationTitle = "Configuration";

    /// <summary>The chord that opens a project's settings.</summary>
    internal static Key ConfigurationKey => Key.F3;

    /// <summary>The key that opens the roadmaps agents have proposed.</summary>
    internal static Key ProposalsKey => Key.F4;

    /// <summary>The key that opens the file problems sweeps found.</summary>
    /// <remarks>
    /// F5 rather than F6, which the toolkit already takes for moving between groups of views.
    /// </remarks>
    internal static Key FileProblemsKey => Key.F5;

    /// <summary>Opens the file problems of the project in view, or of the one selected in the list.</summary>
    /// <returns>When the list has been queued.</returns>
    /// <remarks>
    /// Global rather than a pane's, for the reason the proposals are: a problem with the file location belongs to the
    /// project, not to the agent or conversation under the cursor, and the person should reach it from wherever the
    /// count on the status line is. What is said afterwards counts again, so a dismissal is reflected at once rather than
    /// at the next poll.
    /// </remarks>
    private Task OpenFileProblems()
    {
        if (App is not { } app || (Current ?? Projects.Selected) is not { } project)
        {
            return Task.CompletedTask;
        }

        var client = new BrokerClient(_directory.ClientFor(project));

        _ = FilesProblems.OpenAsync(app, client, includeDismissed: false, Queue, async said =>
        {
            Said = said;

            await CountFileProblemsAsync(project, CancellationToken.None).ConfigureAwait(false);
        });

        return Settled;
    }

    /// <summary>Reads how many file problems are waiting in a project, and shows it while that project is in view.</summary>
    /// <param name="project">The project.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="arriving">Whether the person has just come to this project, when an unknown count shows nothing.</param>
    /// <returns>When the count has been read and the line redrawn.</returns>
    /// <remarks>
    /// Unknown leaves what was shown, as the proposals do: a broker that did not answer has not said there are none. Not
    /// when arriving from another project, whose count would otherwise be shown under this one's name.
    /// </remarks>
    private async Task CountFileProblemsAsync(ProjectSettings project, CancellationToken cancellationToken, bool arriving = false)
    {
        var waiting = await Parley.Client.Files.FileProblemSaid
            .WaitingAsync(new BrokerClient(_directory.ClientFor(project)), cancellationToken)
            .ConfigureAwait(false);

        if ((waiting is null && !arriving)
            || (Current ?? Projects.Selected) is not { } shown
            || !string.Equals(shown.Name.Value, project.Name.Value, StringComparison.Ordinal))
        {
            return;
        }

        if (FileProblems != waiting)
        {
            FileProblems = waiting;
            Relay();
        }
    }

    /// <summary>Opens the proposed roadmaps of the project in view, or of the one selected in the list.</summary>
    /// <returns>When the list has been queued.</returns>
    /// <remarks>
    /// Global rather than a pane's, for the reason the configuration view is: inside a project the focused pane is the
    /// agents or the conversations, and a list of what agents have put forward is neither. It needs no seat, because
    /// confirming, editing and declining a proposal speak as nobody.
    /// </remarks>
    private Task OpenProposals()
    {
        if (App is not { } app || (Current ?? Projects.Selected) is not { } project)
        {
            return Task.CompletedTask;
        }

        // In a conversation, the proposals that came out of it come first, and one of them goes straight to its view.
        if (_place.Viewing == Viewing.Conversation)
        {
            return Proposing.OpenAsync(
                app,
                new BrokerClient(_directory.ClientFor(project)),
                Queue,
                said =>
                {
                    Said = said;

                    return Task.CompletedTask;
                },
                _place.Title);
        }

        // Anywhere else they are a pane of the project, so this goes there: into the project if the person is not in one,
        // and to the pane, where Enter opens one.
        Queue(async token =>
        {
            if (Current is null)
            {
                await GoAsync(ViewPlace.Into(project.Name)).ConfigureAwait(false);
            }

            await SelectAsync(project, token).ConfigureAwait(false);

            // **Only while the project asked about is still in view.** The person can move to another while the read is
            // out; `SelectAsync` then draws nothing, and the pane below would be the other project's, focused or said to
            // have nothing waiting in its name.
            if (Current is not { } shown || !string.Equals(shown.Name.Value, project.Name.Value, StringComparison.Ordinal))
            {
                return;
            }

            if (Roadmaps.Proposals.Count == 0)
            {
                Said = Proposing.NoneWaiting;

                return;
            }

            Focus(Panes.ToList().IndexOf(Roadmaps));
        });

        return Settled;
    }

    /// <summary>Puts what is proposed in its pane, and the project view's arrangement right about it.</summary>
    /// <param name="proposals">The proposals awaiting a decision.</param>
    private void ShowProposals(IReadOnlyList<RoadmapProposal> proposals)
    {
        var changed = (proposals.Count > 0) != (Roadmaps.Proposals.Count > 0);

        Roadmaps.Show(proposals);
        Proposals = proposals.Count;

        // The pane joins or leaves the project view as the count crosses zero, so the arrangement is redone.
        if (changed)
        {
            Relay();
        }
    }

    /// <summary>Puts the confirmed roadmaps in their pane, and the project view's arrangement right about it.</summary>
    /// <param name="roadmaps">What the project holds.</param>
    private void ShowPlans(IReadOnlyList<RoadmapSummary> roadmaps)
    {
        var changed = (roadmaps.Count > 0) != (Plans.Roadmaps.Count > 0);

        Plans.Show(roadmaps);

        // The pane joins or leaves the project view as the count crosses zero, so the arrangement is redone.
        if (changed)
        {
            Relay();
        }
    }

    /// <summary>Opens a confirmed roadmap in its own view.</summary>
    /// <param name="roadmapId">Which roadmap.</param>
    /// <param name="itemNumber">The item to put the cursor on, when reached from that item's conversation; otherwise the next.</param>
    private void OpenPlan(long roadmapId, int? itemNumber = null)
    {
        if (App is not { } app || Current is not { } project)
        {
            return;
        }

        var client = new BrokerClient(_directory.ClientFor(project));
        var me = Held?.Seat.Name ?? PersonSeat.On(project.Name);

        Queue(async token =>
        {
            var read = await BrokerDirectory.ReadAsync(async () =>
                await client.RoadmapAsync(roadmapId, token).ConfigureAwait(false)).ConfigureAwait(false);

            if (read.Value is not { } roadmap)
            {
                Said = Safe.Text(read.Problem ?? "That roadmap could not be read.");

                return;
            }

            // **An archived roadmap is read-only** (SPEC.md §5.7): reached from one of its items' conversations, it opens
            // where Restore and Delete are, never in the view that edits, asks about or starts it.
            if (roadmap.Archived)
            {
                Archiving.Show(app, client, roadmap.Id, me, Queue, said => RoadmapDoneAsync(project, said));

                return;
            }

            // The wait-for graph says whose move an open exchange is; without it the standing is "could not be read",
            // which is said as that and never as not started.
            var waiting = await BrokerDirectory.ReadAsync(async () =>
                await client.WaitingAsync(token).ConfigureAwait(false)).ConfigureAwait(false);

            var view = new PlanView(roadmap, Parley.Client.Roadmaps.ItemStates.Of(roadmap, waiting.Value, me), itemNumber);
            var open = Prompting.Open(app, view);

            view.Closed += (_, _) => Prompting.Close(app, open);

            view.EditRequested += (_, _) =>
            {
                Prompting.Close(app, open);
                EditPlan(app, project, client, roadmap);
            };

            view.AskRequested += (_, _) =>
            {
                Prompting.Close(app, open);
                AskAboutPlan(app, project, client, roadmap);
            };

            view.MergeRequested += (_, _) =>
            {
                Prompting.Close(app, open);
                MergePlanCheck(app, project, client, roadmap);
            };

            view.ArchiveRequested += (_, _) =>
            {
                Prompting.Close(app, open);
                Archiving.Archive(app, client, roadmap, Queue, said => RoadmapDoneAsync(project, said));
            };

            view.ItemChosen += (_, item) =>
            {
                Prompting.Close(app, open);

                // **A line belongs to the conversation it was written in.** Going from one conversation to another item's
                // with words in the box asks first, as leaving with Escape does, rather than carrying them there.
                if (_place.Viewing == Viewing.Conversation
                    && !string.Equals(_place.Conversation, item.ConversationName, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(Line.Written))
                {
                    var asking = Prompting.Choose(DiscardTitle, DiscardDescription, [KeepWriting, Discard]);
                    var token = Prompting.Open(app, asking);

                    asking.Done += (_, chosen) =>
                    {
                        Prompting.Close(app, token);

                        if (chosen == Discard)
                        {
                            Line.Written = string.Empty;
                            Queue(_ => OpenItemAsync(project, item));
                        }
                    };

                    return;
                }

                Queue(_ => OpenItemAsync(project, item));
            };
        });
    }

    /// <summary>Says what archiving, restoring or deleting a roadmap came to, and reads the project's roadmaps again.</summary>
    /// <param name="project">The project.</param>
    /// <param name="said">What to say.</param>
    /// <returns>When the project has been read again.</returns>
    private async Task RoadmapDoneAsync(ProjectSettings project, string said)
    {
        Said = said;

        // Whatever happened, the pane is true afterwards: an archived roadmap leaves it and a restored one comes back.
        await SelectAsync(project, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>What the menu calls the list of archived roadmaps.</summary>
    internal const string ArchivedRoadmapsTitle = Archiving.ListTitle;

    /// <summary>The key that opens the archived roadmaps.</summary>
    /// <remarks>
    /// Global, as the proposals are, because the Roadmaps pane is shown only while a roadmap is in the list, and a project
    /// whose every roadmap is archived must still reach them. F7 rather than F6, which the toolkit takes.
    /// </remarks>
    internal static Key ArchivedRoadmapsKey => Key.F7;

    /// <summary>Opens the archived roadmaps of the project in view, or of the one selected in the list.</summary>
    /// <returns>When the list has been queued.</returns>
    private Task OpenArchivedRoadmaps()
    {
        if (App is not { } app || (Current ?? Projects.Selected) is not { } project)
        {
            return Task.CompletedTask;
        }

        var me = Held?.Seat.Name ?? PersonSeat.On(project.Name);

        _ = Archiving.OpenAsync(app, new BrokerClient(_directory.ClientFor(project)), me, Queue, said => RoadmapDoneAsync(project, said));

        return Settled;
    }

    /// <summary>Opens a confirmed roadmap for editing, and reads the project again once it is saved.</summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="project">The project.</param>
    /// <param name="client">The operator's client for the project.</param>
    /// <param name="roadmap">The roadmap as read, whose revision the save is checked against.</param>
    /// <remarks>
    /// Read again first, because the view it was asked from may have been open while another surface archived it: an
    /// archived roadmap is refused before the editor opens, not when it is saved (SPEC.md §5.7).
    /// </remarks>
    private void EditPlan(IApplication app, ProjectSettings project, BrokerClient client, Roadmap roadmap) =>
        Queue(async token =>
        {
            if (await InTheListAsync(client, roadmap.Id, token).ConfigureAwait(false) is not { } current)
            {
                return;
            }

            Revising.Edit(
                app,
                client,
                current,
                Queue,
                async said =>
                {
                    Said = said;

                    // Whatever happened, the pane is true afterwards.
                    await SelectAsync(project, CancellationToken.None).ConfigureAwait(false);
                });
        });

    /// <summary>Reads a roadmap again, and says why not when it has gone or been archived.</summary>
    /// <param name="client">The project's broker.</param>
    /// <param name="roadmapId">The roadmap.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The roadmap as it is now, or null when it is not in the project's list.</returns>
    /// <remarks>
    /// What edits, asks about or merges a roadmap calls first, so an archived one is refused before anything is sent: the
    /// broker refuses to record a check of one only after its Requests have gone.
    /// </remarks>
    private async Task<Roadmap?> InTheListAsync(BrokerClient client, long roadmapId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);

        var read = await BrokerDirectory.ReadAsync(async () =>
            await client.RoadmapAsync(roadmapId, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

        if (read.Value is not { } roadmap)
        {
            Said = Safe.Text(read.Problem ?? "That roadmap could not be read; it may have been deleted.");

            return null;
        }

        if (roadmap.Archived)
        {
            Said = Archiving.RestoreFirst;

            return null;
        }

        return roadmap;
    }

    /// <summary>Reads the roadmap under the cursor and opens it for editing.</summary>
    /// <returns>When the read has been queued.</returns>
    private Task EditSelectedPlan()
    {
        if (App is not { } app || Current is not { } project || Plans.Selected is not { } summary)
        {
            return Task.CompletedTask;
        }

        var client = new BrokerClient(_directory.ClientFor(project));

        Queue(async token =>
        {
            var read = await BrokerDirectory.ReadAsync(async () =>
                await client.RoadmapAsync(summary.Id, token).ConfigureAwait(false)).ConfigureAwait(false);

            if (read.Value is not { } roadmap)
            {
                Said = Safe.Text(read.Problem ?? "That roadmap could not be read.");

                return;
            }

            EditPlan(app, project, client, roadmap);
        });

        return Task.CompletedTask;
    }

    /// <summary>Goes to an item's conversation, ready to start it when it has not been.</summary>
    /// <param name="project">The project.</param>
    /// <param name="item">The item.</param>
    /// <returns>When the conversation is open and the box is focused.</returns>
    /// <remarks>
    /// <para>
    /// <b>Starting an item is the person's request and adds no operation</b> (SPEC.md §5.7). A conversation that does not
    /// exist yet is opened the way a new one is: named, and the box holding the item's text, unless the person already
    /// wrote in it there. Nothing is sent until the person sends it, so it is their words in the transcript.
    /// </para>
    /// <para>
    /// <b>Only the item's own agent is addressed</b>, never every agent the roadmap names: an item meant for one agent is
    /// not that agent's neighbours' work. An item naming none addresses nobody, and the person chooses from the room,
    /// which lists the whole project.
    /// </para>
    /// </remarks>
    private async Task OpenItemAsync(ProjectSettings project, RoadmapItem item)
    {
        var started = item.Facts is { ConversationExists: true };

        if (!started)
        {
            // An item that is the person's own ticks nobody: they choose who, if anybody, it is sent to.
            _pending = (project.Name.Value, item.ConversationName,
                item.IntendedAgent is { } agent && !PersonSeat.Is(agent) ? [agent] : []);
        }

        await GoAsync(ViewPlace.Into(project.Name).Into(item.ConversationName)).ConfigureAwait(false);

        // Going there emptied a box written elsewhere and kept one written here. An item not begun fills an empty box
        // with its words; what the person wrote in this conversation, the item's words edited or not, stays.
        if (!started)
        {
            // Marked as the item's words in the same turn of the loop that writes them: marked after, from here, a loop
            // later than the wait would show the words unmarked, and Enter would run them as a command.
            Line.Rewrite(now =>
            {
                if (!string.IsNullOrWhiteSpace(now))
                {
                    return now;
                }

                _itemWords = item.Text;

                return item.Text;
            });
        }

        Focus(Panes.ToList().IndexOf(Line));
    }

    /// <summary>Opens one proposal in its own view, and reads the pane again once it is decided.</summary>
    /// <param name="proposal">What was chosen.</param>
    private void ReviewProposal(RoadmapProposal proposal)
    {
        if (App is not { } app || Current is not { } project)
        {
            return;
        }

        Proposing.Open(
            app,
            new BrokerClient(_directory.ClientFor(project)),
            proposal,
            Queue,
            async said =>
            {
                Said = said;

                // Whatever was decided, the pane is true afterwards: a confirmed or declined proposal leaves it.
                await SelectAsync(project, CancellationToken.None).ConfigureAwait(false);
            });
    }

    /// <summary>Opens the confirmed roadmap under the cursor.</summary>
    /// <returns>When the view is open.</returns>
    private Task OpenSelectedPlan()
    {
        _ = Plans.OpenSelected();

        return Task.CompletedTask;
    }

    /// <summary>What the key that goes from an item's conversation to its roadmap is called.</summary>
    internal const string ItemRoadmapTitle = "Open this item's roadmap";

    /// <summary>The letter, with Alt, that goes from an item's conversation to its roadmap.</summary>
    internal const char ItemRoadmapKey = 'o';

    /// <summary>Opens the roadmap the open conversation's item belongs to, with the cursor on that item.</summary>
    /// <returns>When the read has been queued.</returns>
    /// <remarks>By the reservation the export carried, never by the conversation's name (SPEC.md §5.7).</remarks>
    private Task OpenItemRoadmap()
    {
        if (ItemInView is { } item)
        {
            OpenPlan(item.RoadmapId, item.ItemNumber);
        }

        return Task.CompletedTask;
    }

    /// <summary>The live roadmap item of the transcript on screen, when that transcript is the conversation in view.</summary>
    /// <remarks>
    /// Arriving at a conversation relays the transcript before its read lands, so for that while it still holds the
    /// conversation left, and that conversation's item. A roadmap's id is unique only within its project, so offering
    /// the key then opened the roadmap of the same id in the project now in view (lens 1 run 137).
    /// </remarks>
    internal RoadmapItemRef? ItemInView =>
        Transcript.Item is { Removed: false } item
        && Current is { } place
        && _place.Title is { } conversation
        && StillReading(place, conversation)
            ? item
            : null;

    /// <summary>Opens the proposal under the cursor in the roadmaps pane.</summary>
    /// <returns>When the view is open.</returns>
    private Task ReviewSelected()
    {
        _ = Roadmaps.OpenSelected();

        return Task.CompletedTask;
    }

    /// <summary>Opens the settings of the project in view, or of the one selected in the list.</summary>
    /// <returns>When the view is on screen and read.</returns>
    private Task OpenConfiguration() =>
        (Current ?? Projects.Selected) is { } project
            ? GoAsync(ViewPlace.Configure(project.Name))
            : Task.CompletedTask;

    /// <summary>Reads the project's settings into the configuration view.</summary>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>When the view shows what the broker said.</returns>
    /// <remarks>
    /// One read per setting's source. There is one today, the facilitation report, which carries Auto Accept; a
    /// setting added later adds its row here, and the view needs nothing else.
    /// </remarks>
    private async Task ReadConfigurationAsync(CancellationToken cancellationToken)
    {
        if (Current is not { } project)
        {
            return;
        }

        var client = new BrokerClient(_directory.ClientFor(project));

        var read = await BrokerDirectory.ReadAsync(
            async () => await client.FacilitationAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

        if (!read.Reachable)
        {
            Configuration.Unreadable(Safe.Text(read.Problem!));

            return;
        }

        Configuration.Show([AutoAccepting.AsSetting(read.Value!.AutoAccept)]);
    }

    /// <summary>Changes the setting under the cursor, through the door that setting has.</summary>
    /// <returns>When the door is open.</returns>
    private Task ChangeSetting() => Configuration.Selected?.Name switch
    {
        AutoAccepting.Title => AutoAccept(),
        _ => Task.CompletedTask,
    };

    /// <summary>Which pane a view opens focused on.</summary>
    /// <param name="place">The view being arrived at.</param>
    /// <returns>The pane index.</returns>
    /// <remarks>
    /// Every view but one opens on its first pane, which is also its only list. A conversation opens on its
    /// transcript, which is the second: the room is context beside it rather than the thing somebody came for.
    /// </remarks>
    private static int Opening(ViewPlace place) => place.Viewing == Viewing.Conversation ? 1 : 0;

    /// <summary>What the focused region can do, and the letter that does each.</summary>
    /// <returns>The actions, in the order the status line lists them.</returns>
    /// <remarks>
    /// Actions belong to the region that shows the thing acted on: a seat is taken from the agents
    /// region, a question is answered from a transcript, a project is created or removed from the
    /// projects region. That is User Story 2's rule, and having the region answer for its own
    /// actions is what keeps the status line and the keys from drifting apart.
    /// </remarks>
    internal IReadOnlyList<RegionAction> Actions() => From(Context);

    /// <summary>What the focused place offers that was declared in one place or layer.</summary>
    /// <param name="from">The place itself, or one of its layers.</param>
    /// <returns>The actions, empty for a layer the focused place does not list.</returns>
    /// <remarks>
    /// <b>Read from <see cref="CommandManager{TTarget}.Offered"/>, which the key handler reads too</b>, so the status
    /// line, the menus and the keys see the same layers in every place. Asking for a layer by name instead named its keys
    /// in a place whose keys it did not answer.
    /// </remarks>
    private IReadOnlyList<RegionAction> From(KeyContext from) =>
        [.. Offered().Where(offered => offered.From == from).Select(offered => offered.Action)];

    /// <summary>Everything the focused place offers, its own commands filed under what the place is about.</summary>
    /// <returns>The actions, each with where it was declared.</returns>
    private IReadOnlyList<OfferedAction> Offered()
    {
        var context = Context;

        return [.. _commands.Offered(context, this).Select(offered => offered.From == context && offered.Action.Category is null
            ? offered with { Action = offered.Action with { Category = Belongs() } }
            : offered)];
    }

    /// <summary>The menus the bar offers, left to right.</summary>
    /// <returns>The categories that have anything under them.</returns>
    /// <remarks>
    /// <para>
    /// <b>F10 opens the first menu</b> and Left and Right walk the rest; Alt and a letter is an action's key,
    /// so a plain character is never an action.
    /// </para>
    /// <para>
    /// <b>What is on it is the focused region's, plus what belongs to no region.</b> It therefore
    /// changes as Tab moves, which is the point rather than a flicker: a menu offering <i>Withdraw…</i>
    /// while the projects pane has focus would have no agent to act on.
    /// </para>
    /// </remarks>
    internal IReadOnlyList<string> BarTitles() => [.. MenuRow.Menus(Bar()).Select(menu => menu.Title)];

    /// <summary>Everything the bar reads: this region's actions, the message line's, and the global.</summary>
    /// <returns>The actions, in no particular order — <c>MenuRow</c> decides the order.</returns>
    /// <remarks>
    /// One list assembled in one place, so the bar and the keys that open its menus cannot disagree
    /// about what is on it. It is the focused place and whatever layers the command table lists for it, read in one
    /// call, so a new layer is declared there and appears here with nothing else changed.
    /// </remarks>
    private IReadOnlyList<RegionAction> Bar() => [.. Offered().Select(offered => offered.Action)];

    /// <summary>Runs what a menu line names, as the bar offers it now.</summary>
    /// <param name="stroke">The line's key.</param>
    /// <param name="label">The line's label, as written on the menu.</param>
    /// <remarks>
    /// Found again rather than carried by the line; <see cref="MenuBarView"/>'s constructor says why. A line
    /// that no longer matches anything runs nothing — the menu was built for a screen that has since
    /// changed, and guessing which action it meant is the one thing this must not do.
    /// </remarks>
    private void RunFromMenu(string stroke, string label)
    {
        var chosen = MenuRow.Menus(Bar())
            .SelectMany(menu => menu.Items)
            .FirstOrDefault(item => !item.Divides && item.Stroke == stroke && item.Label == label);

        if (chosen?.Action is { } action)
        {
            _ = action.Run();
        }
    }

    /// <summary>What can be done wherever the cursor is, rather than to what it is on.</summary>
    /// <returns>The actions no region owns.</returns>
    /// <remarks>
    /// <para>
    /// <b>A third source beside <see cref="Actions"/> and <see cref="Messaging"/>.</b> The bar is scoped to the focused region because an action belongs to the region showing
    /// the thing it acts on — but what the keys are, and which build this is, are about neither a
    /// region nor a selection. Scoping them would put Help under six different menus or under none.
    /// </para>
    /// <para>
    /// Both are also reachable by key: <c>?</c> opens the actions and the build is on the status line.
    /// Here they are <em>named</em> where somebody looking for them would look.
    /// </para>
    /// </remarks>
    internal IReadOnlyList<RegionAction> Global() => From(KeyContext.Everywhere);

    /// <summary>Where the cursor is, as the command table names places.</summary>
    /// <remarks>
    /// Read from the focused pane, so a pane that is on screen only once a roadmap exists is a place like any other:
    /// the table was checked for it before it was ever shown.
    /// </remarks>
    internal KeyContext Context => FocusedOf(Panes) switch
    {
        ProjectsRegion => KeyContext.Projects,
        AgentsRegion => KeyContext.Agents,
        ConversationsRegion => KeyContext.Conversations,
        TranscriptRegion => KeyContext.Transcript,
        RoomRegion => KeyContext.Room,
        LineRegion => KeyContext.Line,
        PlansRegion => KeyContext.Plans,
        RoadmapsRegion => KeyContext.Roadmaps,
        ConfigurationRegion => KeyContext.Configuration,
        _ => KeyContext.Elsewhere,
    };

    /// <summary>The command table this surface was built with.</summary>
    internal CommandManager<Shell> CommandTable => _commands;

    /// <summary>What the focused region's actions are about, unless one says otherwise.</summary>
    /// <returns>The category.</returns>
    /// <remarks>
    /// <para>
    /// <b>The region supplies the default and an action may override it.</b> The region a thing is acted on
    /// from is nearly always what the thing is about, so stating it on every action would be many chances to
    /// state it inconsistently. The exceptions — Health and the web UI belong to the deployment however they
    /// are reached — say so where they are built.
    /// </para>
    /// <para>
    /// The action still carries it once built, which is what the menu, the status line and the
    /// <c>?</c> dialog read. None of them asks a region anything.
    /// </para>
    /// </remarks>
    private ActionCategory Belongs() => FocusedOf(Panes) switch
    {
        ProjectsRegion => ActionCategory.Project,
        AgentsRegion => ActionCategory.Agent,
        ConversationsRegion => ActionCategory.Conversation,
        TranscriptRegion => ActionCategory.Conversation,
        RoomRegion => ActionCategory.Conversation,
        LineRegion => ActionCategory.Conversation,
        ConfigurationRegion => ActionCategory.Project,
        _ => ActionCategory.View,
    };

    /// <summary>What Enter on an agents-list row is called, on the status line and in the menu.</summary>
    internal const string RowMenuTitle = "What can be done with this row";

    /// <summary>What the row menu offers on the person's own row to see their conversations.</summary>
    internal const string YourConversationsTitle = "Your conversations";

    /// <summary>What the row menu offers on an agent's row to start a conversation with it, before the name.</summary>
    internal const string StartWithTitle = "Start a conversation with ";

    /// <summary>What the row menu offers on an agent's row to see its conversations.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns>The label.</returns>
    internal static string ConversationsOfTitle(string agent) => $"Conversations {agent} is in";

    /// <summary>What the row menu offers on an agent a start reaches; the menu's title names it.</summary>
    internal const string StartThisTitle = nameof(AgentAct.Start);

    /// <summary>What the person chooses to leave a start waiting for memory.</summary>
    private const string LetItWait = "Let it wait";

    /// <summary>What the row menu offers on an agent a restart reaches.</summary>
    internal const string RestartThisTitle = nameof(AgentAct.Restart);

    /// <summary>What the row menu offers on an agent a stop reaches.</summary>
    internal const string StopThisTitle = nameof(AgentAct.Stop);

    /// <summary>What the row menu offers on a running agent a node that is gone left behind, to end its process, before the name.</summary>
    internal const string KillThisTitle = "Kill process of ";

    /// <summary>The choice that leaves a running agent alone.</summary>
    private const string KeepItRunning = "Keep it running";

    /// <summary>
    /// Opens what can be done with the row under the cursor in the agents list.
    /// </summary>
    /// <returns>When the menu is open.</returns>
    /// <remarks>
    /// <para>
    /// <b>A row is where somebody already is when they want to act on it</b>, so Enter on a row opens what can
    /// be done with it.
    /// </para>
    /// <para>
    /// <b>Built from the action table rather than a list of its own</b>, where an action already exists: a label written
    /// twice is one that can differ between this menu, the status line and <c>?</c>. Two entries are new because nothing
    /// offered them — a conversation with this agent, and the list filtered to its conversations.
    /// </para>
    /// <para>
    /// <b>Retire, reinstate and purge are never here</b>: they stay in the Agent menu and on their own keys, behind
    /// the typed name, so a row menu opened by the most ordinary key there is can never be one arrow away from
    /// withdrawing anybody. Anything that cannot be done right now is left out rather than offered and then refused.
    /// </para>
    /// </remarks>
    private Task RowMenu()
    {
        // With agents ticked, Enter is about them and not about the row the cursor is on.
        if (Agents.Ticked is { Count: > 0 } ticked)
        {
            return TickedMenu(ticked);
        }

        if (App is not { } app || Agents.Selected is not { } row || !AgentName.TryCreate(row.Name, out var name))
        {
            return Task.CompletedTask;
        }

        var entries = new List<(string Label, Func<Task> Run)>();
        var agent = Agents.SelectedEverywhere;

        // One being moved is started and stopped by its move alone.
        var everywhere = Agents.SelectedMove is null ? agent : null;

        if (PersonSeat.Is(name))
        {
            if (Seats is not null)
            {
                entries.Add((Participation.StartTitle, Start));
            }

            entries.Add((YourConversationsTitle, () => ShowConversationsOf(name)));

        }
        else if (!row.Seat)
        {
            // What a stopped agent's row is opened for comes first.
            if (everywhere is { Stopped: true })
            {
                entries.AddRange(OfAStopped(everywhere));
            }

            if (Seats is not null)
            {
                entries.Add((StartWithTitle + name.Value, () => Compose(inConversation: null, to: name)));
            }

            entries.Add((ConversationsOfTitle(name.Value), () => ShowConversationsOf(name)));

            // The agent's own actions as the table already offers them — what it is responsible for — and nothing
            // that withdraws it.
            entries.AddRange(_commands.Live(KeyContext.Agents, this)
                .Where(action => action.Key is 'n')
                .Select(action => (action.Label, action.Run)));

            // Nothing starts one being moved: its steps, below, are what is offered instead.
            if (Agents.SelectedMove is null && SelectedRecord is { } waits && MemoryHolds.AnyFor(waits) is not null)
            {
                entries.Add((MemoryHolds.Act, StartSelectedAnyway));
            }
            else if (everywhere is { Stopped: false } && AgentActs.Reaches(AgentAct.Start, everywhere))
            {
                entries.Add((StartThisTitle, () => StartThem([everywhere])));
            }

            // The coordinator merges roadmap check answers and nothing else (SPEC.md §5.7); never Parley, and never a retired agent,
            // which can be sent nothing. What the entry does is said, with who coordinates now, before anything changes.
            if (Agents.SelectedStanding is { Retired: false } && !Facilitation.Is(name))
            {
                entries.Add((CoordinatorTitle, CoordinateSelected));
                entries.Add((MemoryHolds.See, () => ShowMemory(name.Machine)));
            }

            if (Agents.SelectedStanding is { Retired: false } active)
            {
                if (Agents.SelectedMove is { } moving)
                {
                    entries.Add((MoveView.Heading, () => ShowMove(moving)));
                }
                else if (active.Standing != Standing.Moving && SelectedRecord is { } record && Moves.CannotStart(record) is null)
                {
                    entries.Add((Moves.Act, MoveSelected));
                }
            }

            // One a node that is gone left running can be ended, not stopped: nothing holds it to wait for its turn.
            if (Agents.SelectedStanding is { Running: true } left
                && (left.Standing == Standing.Left

                    // Being moved is said before either, and its steps send the person here for this.
                    || (Agents.SelectedMove is not null && SelectedRecord is { Presence: AgentPresence.Running, Unsupervised: true })))
            {
                entries.Add((KillThisTitle + name.Value, KillSelected));
            }

            // Which of the two reaches it is the one rule's, the same as for ticked agents (SPEC.md §14).
            if (everywhere is { Stopped: false })
            {
                entries.AddRange(new[] { AgentAct.Restart, AgentAct.Stop }
                    .Where(act => AgentActs.Reaches(act, everywhere))
                    .Select(act => (act.ToString(), (Func<Task>)(() => AskAbout(act, [everywhere])))));
            }
        }

        if (entries.Count == 0)
        {
            return Task.CompletedTask;
        }

        var menu = Prompting.Choose(
            agent is null ? row.Name : AgentActs.Called(agent, MachineName.Current),
            AboutTheStop(everywhere) ?? "What to do with this row.",
            [.. entries.Select(e => e.Label)]);
        var token = Prompting.Open(app, menu);

        menu.Done += (_, chosen) =>
        {
            Prompting.Close(app, token);

            if (entries.FirstOrDefault(e => e.Label == chosen) is { Run: { } run })
            {
                _ = run();
            }
        };

        return Task.CompletedTask;
    }

    /// <summary>Starts an agent the room named as never run, says whether it registered, and includes it in the line once it has.</summary>
    /// <param name="role">The role the catalogue knows it by.</param>
    private void StartUnstarted(string role)
    {
        if (Current is not { } project || _place.Title is not { } conversation)
        {
            return;
        }

        Said = $"Starting '{role}' and waiting up to {(int)Starting.Patience.TotalSeconds} seconds for it to register...";

        Queue(async token =>
        {
            Said = await Adding.StartAsync(
                (asked, agent, t) => StartAnswerAsync(asked, agent, "a person started it from the room", t),
                RegisteredIn,
                role,
                project,
                token).ConfigureAwait(false);

            // The room again, so it moves from "never run" to an agent in the list once it has registered.
            await OpenAsync(project, conversation, token).ConfigureAwait(false);

            // **Ticking it was asking for it to be in the line, so it is once it can be.** The tick on its row meant include
            // it; starting it was only the step that made that possible. An agent that did not register stays unticked and
            // the status line has said so.
            if (AgentName.TryCreate($"{role}@{MachineName.Current}", out var started)
                && Drafting is { } draft
                && (await RegisteredIn(project, started, token).ConfigureAwait(false)).Value)
            {
                draft.Widen(started);
                Room.Address(draft.Recipients);
            }
        });
    }

    /// <summary>Says how the memory of a computer stands and what waits for it, as the web console's Computers page does.</summary>
    /// <param name="machine">The computer.</param>
    /// <returns>When it is being asked.</returns>
    private Task ShowMemory(string machine)
    {
        if (App is not { } app)
        {
            return Task.CompletedTask;
        }

        Said = $"Asking {machine}...";

        Queue(async token =>
        {
            // Every project that shares the computer, because a node names to each broker only that project's own work.
            var (all, _) = await Computers.ReadMemoryAsync(_directory, TimeSpan.FromHours(1), token).ConfigureAwait(false);

            if (all.FirstOrDefault(one => string.Equals(one.Name, machine, StringComparison.OrdinalIgnoreCase)) is not { } computer)
            {
                Said = $"{machine} could not be read.";

                return;
            }

            const string Learnt = "What work usually takes";
            IReadOnlyList<MemoryKind> kinds = computer.Report is { Count: not MemoryCount.NotRead } report ? report.Kinds : [];
            var says = Prompting.Choose(
                $"Memory on {computer.Name}",
                string.Join('\n', MemoryWords.Lines(computer).Select(line => Safe.Text(line))),
                kinds.Count > 0 ? ["Close", Learnt] : ["Close"]);

            Said = string.Empty;

            var opened = Prompting.Open(app, says);

            says.Done += (_, chosen) =>
            {
                Prompting.Close(app, opened);

                if (chosen == Learnt)
                {
                    ShowKinds(app, computer.Name, kinds, computer.Report!.RunsNeeded);
                }
            };
        });

        return Task.CompletedTask;
    }

    // Choosing one has the computer forget it, as Forget on the web console's page does. Nothing is lost by it but the measuring.
    private void ShowKinds(IApplication app, string machine, IReadOnlyList<MemoryKind> kinds, int needed)
    {
        var offered = kinds.DistinctBy(Says).ToDictionary(Says, StringComparer.Ordinal);
        var menu = Prompting.Choose(
            $"What work usually takes on {machine}",
            "Choose one to have it forgotten, when it has changed a lot. Parley then measures it again.",
            [Prompting.Cancel, .. offered.Keys]);
        var opened = Prompting.Open(app, menu);

        menu.Done += (_, chosen) =>
        {
            Prompting.Close(app, opened);

            if (chosen is not null && offered.TryGetValue(chosen, out var kind))
            {
                Queue(async token => Said = Safe.Text(await Computers.ForgetKindAsync(_directory, machine, kind, token).ConfigureAwait(false)));
            }
        };

        string Says(MemoryKind kind) => Safe.Text(MemoryWords.Takes(kind, needed));
    }

    /// <summary>Lets this agent's work go on though its machine is short of memory, once the person has read what that comes to.</summary>
    /// <returns>When the description is open.</returns>
    private Task StartSelectedAnyway()
    {
        if (App is not { } app
            || Current is not { } project
            || Agents.Selected is not { } row
            || !AgentName.TryCreate(row.Name, out var agent))
        {
            return Task.CompletedTask;
        }

        var menu = Prompting.Choose(MemoryHolds.Act, MemoryHolds.Asks(agent.Value), [LetItWait, MemoryHolds.Act]);
        var opened = Prompting.Open(app, menu);

        menu.Done += (_, chosen) =>
        {
            Prompting.Close(app, opened);

            if (chosen != MemoryHolds.Act)
            {
                return;
            }

            Queue(async token =>
            {
                var went = await BrokerDirectory.ReadAsync(() => new BrokerClient(_directory.ClientFor(project))
                    .StartAnywayAsync(agent, "a person let it through from its row", token)).ConfigureAwait(false);

                Said = went.Problem ?? (went.Value ? MemoryHolds.LetThrough : MemoryHolds.NoLonger);

                await SelectAsync(project, token).ConfigureAwait(false);
            });
        };

        return Task.CompletedTask;
    }

    /// <summary>Asks a project's broker to start an agent, for a place that needs only whether it was asked.</summary>
    /// <param name="project">The project asked.</param>
    /// <param name="agent">The agent, by its name there.</param>
    /// <param name="because">Who asked, for the record.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether its node was asked. A start its checkout stopped (feature 065) is a problem, as a broker that did not
    /// answer is: nothing started, and the words say why.</returns>
    private async Task<ProjectRead<bool>> AskToStartAsync(
        ProjectSettings project, AgentName agent, string because, CancellationToken cancellationToken)
    {
        var answer = await StartAnswerAsync(project, agent, because, cancellationToken).ConfigureAwait(false);

        return Starting.Read(agent, answer);
    }

    private Task<ProjectRead<StartAnswer>> StartAnswerAsync(
        ProjectSettings project, AgentName agent, string because, CancellationToken cancellationToken) =>
        BrokerDirectory.ReadAsync(() =>
            new BrokerClient(_directory.ClientFor(project)).StartAsync(agent, because, cancellationToken));

    /// <summary>Asks this agent's machine to end the process a node that is gone left running, once the person has read what it costs.</summary>
    /// <returns>When the description is open.</returns>
    /// <remarks>
    /// The same deliberate act as a stop's: choosing the second entry of a menu that describes it, keeping it running being
    /// the first. The operator operation the web console uses (§10.2 <c>kill</c>).
    /// </remarks>
    private Task KillSelected()
    {
        if (App is not { } app
            || Current is not { } project
            || Agents.Selected is not { } row
            || !AgentName.TryCreate(row.Name, out var agent))
        {
            return Task.CompletedTask;
        }

        var act = KillThisTitle + agent.Value;
        var stopped = SelectedRecord is { Stopped: true };
        var menu = Prompting.Choose(act, StoppingWords.Killing(agent.Value, stopped), [KeepItRunning, act]);
        var opened = Prompting.Open(app, menu);

        menu.Done += (_, chosen) =>
        {
            Prompting.Close(app, opened);

            if (chosen != act)
            {
                return;
            }

            Queue(async token =>
            {
                var client = new BrokerClient(_directory.ClientFor(project));
                var asked = await BrokerDirectory.ReadAsync(async () =>
                    await client.KillAsync(agent, "a person ended it from its row", token).ConfigureAwait(false))
                    .ConfigureAwait(false);

                Said = asked.Problem ?? StoppingWords.KillOutcome(agent.Value, asked.Value);

                await SelectAsync(project, token).ConfigureAwait(false);
            });
        };

        return Task.CompletedTask;
    }

    /// <summary>Opens the menu of what the focused region can do.</summary>
    /// <returns>When the menu is open.</returns>
    internal Task Offer()
    {
        var actions = Actions();
        var back = BackLabel;

        // **Going back heads the list and leaving ends it**, so the menu opens even on a region with no
        // actions: no action exists only as a key.
        //
        // Back is first because it changes nothing, which is the ordering ChoiceDialog is built on;
        // quitting is last for the same reason read the other way round.
        if (App is not { } app)
        {
            return Task.CompletedTask;
        }

        // The message's actions are in the menu for the reason back and quit are: no action on this
        // surface exists only as a key, and a status line too narrow to list them has taken their
        // captions off the screen.
        var about = Messaging();

        var menu = Prompting.Choose(
            ActionsTitle,
            // The build beside the pane's name, for the narrow terminal whose status line has already dropped it.
            $"{NameOf(FocusedOf(Panes))} · {VersionLabel}",
            [
                .. back is null ? [] : new[] { back },
                .. about.Select(Detailed),
                .. actions.Select(Detailed),
                QuitLabel,
            ]);

        var token = Prompting.Open(app, menu);

        menu.Done += (_, chosen) =>
        {
            Prompting.Close(app, token);

            if (back is not null && string.Equals(chosen, back, StringComparison.Ordinal))
            {
                _ = BackAsync();

                return;
            }

            if (string.Equals(chosen, QuitLabel, StringComparison.Ordinal))
            {
                Quit();

                return;
            }

            if (about.Concat(actions).FirstOrDefault(a => Detailed(a) == chosen) is { } taken)
            {
                _ = taken.Run();
            }
        };

        return Task.CompletedTask;
    }

    /// <summary>The seat this person holds, if they hold one.</summary>
    /// <remarks>
    /// **The seat's setter is the one place its side effects live**, so no caller can set it and forget one.
    /// </remarks>
    internal SeatHold? Held
    {
        get;

        private set
        {
            if (field is { } previous)
            {
                previous.TidyingChanged -= SayTidying;
            }

            field = value;

            // Told on the seat's stream when the broker rewrites its store, which holds everything up meanwhile.
            if (field is { } held)
            {
                held.TidyingChanged += SayTidying;
            }

            // **The draft is kept.** It is who a line goes to in this conversation, and the seat it is drafted
            // as is the broker's and outlives a dropped stream (`SendAfterIdleTests`).
            // **Nor is the count.** It is the person's mail, which waits for them whether or not this surface
            // holds a stream; the next ask refreshes it either way.

            // The line says what it needs the moment the seat changes, rather than at the next read. A person
            // who has just lost a seat must not be looking at a preview of what Enter would have done.
            Line?.Show(Drafting, field is not null);
        }
    }

    /// <summary>
    /// Keeps the person marked here while somebody is at the terminal, and lets the broker read them as away when
    /// nobody has been.
    /// </summary>
    /// <param name="now">The current instant.</param>
    /// <remarks>
    /// <para>
    /// <b>Called on every draw, and that is what makes the idle rule apply at all.</b> Without a hook the stream
    /// would be dropped only when the process ended, and a terminal left open overnight would mark the person here
    /// all night — the false presence <c>SeatBook.IdleAfter</c> exists to prevent.
    /// </para>
    /// <para>
    /// <b>Nothing is said when the stream is dropped, because nothing was taken from the person</b>. The broker
    /// never releases the seat: an agent that asks meanwhile is told the person has it, the mail waits, and the
    /// next key takes the stream back (<see cref="Touched"/>).
    /// </para>
    /// <para>
    /// The touch is dated from the last key or click, not from the draw: a terminal redraws whether or not anybody is
    /// at it, and a touch taken at the moment of drawing would keep an abandoned terminal here for ever.
    /// </para>
    /// </remarks>
    internal void Tick(DateTimeOffset now)
    {
        // **`Current` rather than `Projects.Selected`.** Two readers of "which project is this" on different
        // accessors is how they come to disagree, which is this repository's most-repeated defect and the whole
        // argument for `Current` existing.
        if (Seats is null || Current is not { } project)
        {
            return;
        }

        Seats.Touch(_touched);
        Seats.Sweep(now);

        var was = Held;
        Held = Seats.Held(project.Name.Value);

        // The count belongs to the seat, so the watch starts with one; setting Held drops it again.
        if (Held is not null && was is null)
        {
            WatchMail();
        }
    }

    /// <summary>
    /// Takes the person's seat in a project if nothing holds it now, and says why when it cannot be taken.
    /// </summary>
    /// <param name="project">The project.</param>
    /// <param name="registry">Its registry, when it has just been read; null to read it.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>When the seat is held, or its absence has been said.</returns>
    /// <remarks>
    /// <para>
    /// <b>No name is asked for and none is typed</b>. The broker provides the person seat in every project
    /// it serves, and this attaches as the row its registry names. It runs when the terminal opens, for every project,
    /// and again on the next key after an idle drop.
    /// </para>
    /// <para>
    /// <b>A broker that did not answer is not reported here</b>: the agents region already says so, and saying it twice
    /// on every refresh would bury whatever the person did say. What is reported is the one case nothing else shows —
    /// a broker that answered and has no seat for a person — and only when it changes.
    /// </para>
    /// </remarks>
    private async Task EnsureSeatAsync(
        ProjectSettings project, IReadOnlyList<AgentRecord>? registry, CancellationToken cancellationToken)
    {
        if (Seats is null)
        {
            return;
        }

        var outcome = await Seats.EnsureAsync(
            project,
            async token => registry ?? (await BrokerDirectory.ReadAsync(async () =>
                await new BrokerClient(_directory.ClientFor(project))
                    .RegistryAsync(token).ConfigureAwait(false)).ConfigureAwait(false)).Value,
            cancellationToken).ConfigureAwait(false);

        if (outcome.Problem is { } problem && outcome.Problem != _seatProblem && registry is not null)
        {
            Said = problem;
        }

        _seatProblem = outcome.Problem;

        if (Current is { } current && current.Name == project.Name)
        {
            var was = Held;
            Held = outcome.Hold;

            if (Held is not null && was is null)
            {
                WatchMail();
            }
        }
    }

    /// <summary>What is said when something would be sent and this terminal is not connected as the person.</summary>
    /// <remarks>
    /// The key that asked has already started reconnecting (<see cref="Touched"/>), so the sentence can promise that a
    /// moment will do. When the broker is down or has no seat for the person, the agents region and the message line say why.
    /// </remarks>
    internal const string NotConnected =
        "You are not connected to this project, so nothing was sent.";

    /// <summary>Says that this terminal is not connected, and why when the broker has said why.</summary>
    /// <remarks>
    /// The reason is the last one the broker gave for refusing the connection, so a version mismatch reads as one
    /// rather than as a connection that is "reconnecting" and never does.
    /// </remarks>
    private string Unconnected(string lead) =>
        _seatProblem is { } why ? $"{lead} {why}" : $"{lead} Trying to reconnect.";

    /// <summary>Said when Enter is pressed before the conversation has been read, so there is nobody to send to yet.</summary>
    /// <remarks>
    /// The send asks for the read as it says this, so the sentence is a promise the surface is keeping, not a guess.
    /// </remarks>
    private const string NotReadYet =
        "This conversation is still being read, so nothing was sent. Press Enter again in a moment.";

    /// <summary>Said when the box may still hold words written in another conversation.</summary>
    /// <remarks>
    /// "May": the box was not emptied on arrival because the loop was too late, and the person may have typed since.
    /// </remarks>
    internal const string WrittenElsewhere =
        "These words may have been written in another conversation, so nothing was sent. Press Enter again to send them here.";

    /// <summary>Said when somebody joined or left since the preview was drawn, so the line would not go where it said.</summary>
    /// <remarks>Most often met on coming back from being away, when the preview was drawn before the person left.</remarks>
    private const string RecipientsChangedWhileAway =
        "Who this goes to changed since it was shown, so nothing was sent. Check who it goes to above, then press " +
        "Enter again.";

    /// <summary>The last reason a seat could not be taken, so the same one is not said again on every refresh.</summary>
    private string? _seatProblem;

    /// <summary>The compatibility warning last said, so an unchanged one is not said again on every refresh.</summary>
    private string _lastWarning = string.Empty;

    /// <summary>Whether a seat is already being taken again after an idle drop, so a burst of keys asks once.</summary>
    private int _retaking;

    /// <summary>Where seats are held, or null when this surface cannot seat anybody.</summary>
    internal SeatBook? Seats { get; init; }

    /// <summary>
    /// The manifest this machine's projects are named in, or null when there is none.
    /// </summary>
    /// <remarks>
    /// A directory built from an explicit list is somebody else's list, and inventing a path to
    /// write into would put a project somewhere they were not looking. The actions that write say
    /// so rather than guessing.
    /// </remarks>
    internal string? ManifestPath { get; init; }

    /// <summary>
    /// This machine's node catalogue, or null to work it out from the manifest.
    /// </summary>
    /// <remarks>
    /// <b>Passed in rather than read from the environment.</b> The node reads <c>PARLEY_NODE_CONFIG</c>, so
    /// this has to agree with it, but a test that builds this surface in process would inherit the
    /// developer's setting and write into the live catalogue.
    /// <para>
    /// It joins <see cref="Opener"/> and <see cref="Copier"/>: resolved once by whoever builds the shell,
    /// and replaceable by a test. Ambient state read at the bottom of a call stack is unreachable from the top.
    /// </para>
    /// </remarks>
    internal string? CataloguePath { get; init; }

    /// <summary>Who the line in each conversation goes to, kept across restarts.</summary>
    /// <remarks>
    /// For this run only unless whoever builds the shell names a file, for the reason <see cref="CataloguePath"/> is
    /// passed in: a driven test must never write into a real machine's Parley folder.
    /// </remarks>
    internal AddressBook Addressing { get; init; } = new(null);

    /// <summary>The project and conversation the current draft was built for.</summary>
    /// <remarks>
    /// <b>A draft belongs to one conversation.</b> Carrying one conversation's narrowing into another would
    /// address its line to an agent that is not in it, and sending would pull that agent in.
    /// </remarks>
    private (string Project, string Conversation)? _drafted;

    /// <summary>The stream the draft was built through, so a send can tell a draft from before the person was away.</summary>
    /// <remarks>
    /// While away there is no stream, so the follow leaves the draft alone; coming back takes a new one. A draft whose
    /// stream is not the one held now was built from the conversation as it stood before the person left.
    /// </remarks>
    private SeatHold? _draftedWith;

    /// <summary>What this machine's supervisor runs, or null for none or unknown.</summary>
    internal InstalledEntry? Installed { get; init; }

    /// <summary>The log view, while one is open.</summary>
    internal LogView? Log { get; private set; }

    /// <summary>Opens the form that creates a project.</summary>
    /// <returns>When the form is open.</returns>
    internal Task Create() =>
        App is { } app && Manifest() is { } manifest
            ? Naming.OpenCreateAsync(app, manifest, Projects.Projects, Installed, Queue, Reporting)
            : Task.CompletedTask;

    /// <summary>Opens the dialog that removes a project from this machine.</summary>
    /// <returns>When the dialog is open.</returns>
    internal Task Remove() =>
        App is { } app && Manifest() is { } manifest && Projects.Selected is { } project
            ? Removing.OpenAsync(app, manifest, project, Queue, async (said, gone) =>
            {
                Said = said;

                if (gone)
                {
                    await RefreshAsync(_reading.Token).ConfigureAwait(false);
                }
            })
            : Task.CompletedTask;

    /// <summary>Opens the flow that makes a folder of repositories into agents.</summary>
    /// <returns>When the first dialog is open.</returns>
    /// <remarks>
    /// <b><see cref="Current"/> rather than the projects region's selection</b>, for the reason
    /// <see cref="Add"/> and <see cref="Withdraw"/> both say: a project view gives another region
    /// the screen, so the projects list may be off screen and never filled, and the action would
    /// run having silently acted on nothing.    ///
    /// <para>
    /// The folder browsed to is remembered in <see cref="_lastAdded"/>, the same field adding one
    /// repository uses. They are the same question asked twice — which folder holds the checkouts —
    /// and two memories of it would disagree the first time somebody used both.
    /// </para>
    /// </remarks>
    private Task Enrol() =>
        App is { } app
            ? Onboarding.OpenAsync(
                app,
                Current,
                Projects.Projects,
                ManifestPath,
                StartedIn,
                _lastAdded,
                folder => _lastAdded = folder,
                Queue,

                // The activities come off the rows before the registry is read again, so the list drawn next
                // says where each agent landed rather than what it was last doing.
                async said =>
                {
                    Agents.ClearActivity();

                    await Reporting(said).ConfigureAwait(false);
                },

                // **Shown on each agent's row while it happens**, because each agent is started and waited for
                // in turn and a screen that says nothing for a minute looks hung. The catalogue is read again
                // each time because an agent being enrolled was not in it when the rows were last drawn.
                (role, doing) => Agents.Activity(role, doing, Catalogue()))
            : Task.CompletedTask;

    /// <summary>Opens the selected project's broker log and follows it.</summary>
    /// <returns>When the view is open.</returns>
    internal Task FollowLog()
    {
        if (App is not { } app || Projects.Selected is not { } project)
        {
            return Task.CompletedTask;
        }

        if (LogView.Open(app, project, Installed, string.Empty, said => Said = said)
            is not var (view, token))
        {
            return Task.CompletedTask;
        }

        Log = view;

        view.Closing += (_, _) =>
        {
            Log = null;

            _ = view.StopAsync();

            Prompting.Close(app, token);
        };

        return Task.CompletedTask;
    }

    /// <summary>Opens the web console in a browser.</summary>
    /// <returns>When it has been asked for.</returns>
    /// <remarks>
    /// The surface keeps running whether or not a browser starts. There is no browser on a headless
    /// machine and no <c>xdg-open</c> on a minimal container, and both are ordinary places to run
    /// this.
    /// <para>
    /// <b>The thing on screen, not the front page.</b> A key that always opened the console's home
    /// page would make somebody navigate it from scratch to reach what they were already looking
    /// at, which is worse than having no key. The address comes from <see cref="Deep"/> so the
    /// terminal cannot deep-link to a route the console has renamed — the same defect as the
    /// hand-copied port, one layer up and with a worse symptom, since a 404 reads as the console
    /// being broken rather than the link being wrong.
    /// </para>
    /// </remarks>
    private Task OpenConsole()
    {
        Opener(said => Said = said, Deep.For(ConsoleAddress, _place));

        return Task.CompletedTask;
    }

    /// <summary>
    /// How this surface hands an address to a browser.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A seam, so the suite never opens the developer's browser.</b> Pressing
    /// <see cref="BrowserKey"/> on a driven surface reaches the same <c>Process.Start</c> as
    /// <c>Launch.Open</c>, so tests replace this.
    /// </para>
    /// <para>
    /// <b>An instance property rather than a static hook.</b> Test classes run in parallel and
    /// every one of them builds its own surface, so a static would be the process-global state
    /// this repository already keeps one semaphore to avoid. Nothing in production sets it: the
    /// default is the real launcher, so the shipped path is the one that has no seam in it.
    /// </para>
    /// </remarks>
    internal Func<Action<string>, string, bool> Opener { get; set; } = Launch.Open;


    /// <summary>Opens placed files and folders on this machine (SPEC.md §10.2).</summary>
    /// <remarks>
    /// A seam, for exactly the reason <see cref="Opener"/> is one: a suite that pressed Open would launch an editor on
    /// the machine of whoever ran it. <c>Driving.Show</c> replaces it on every driven surface.
    /// </remarks>
    internal Parley.Client.Files.LocalLauncher FileLauncher { get; set; } = Parley.Client.Files.LocalLauncher.ForThisMachine;

    /// <summary>The key that hands whatever is on screen to a browser.</summary>
    /// <remarks>
    /// A function key, because Alt plus a letter is for actions and <c>?</c> is the action
    /// list. It is listed among what each view can do rather than left as knowledge somebody has to
    /// have, which is the rule no action exists only as a key.
    /// </remarks>
    internal static Key BrowserKey => Key.F8;

    /// <summary>
    /// The key that leaves the surface.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It is bound here because the toolkit binds it nowhere.</b> A chord rather than a letter, for
    /// <see cref="BrowserKey"/>'s reason, and Ctrl+Q because it is what a person coming from any other
    /// terminal application will try first.
    /// </para>
    /// </remarks>
    internal static Key QuitKey => Key.Q.WithCtrl;

    /// <summary>How the status line and the menu name leaving.</summary>
    internal const string QuitLabel = "Ctrl+Q: Quit";

    /// <summary>Which build this is, as the status line and the actions menu say it.</summary>
    /// <remarks>
    /// This tool's own version, not the broker's: they are installed apart and can differ, and the broker's
    /// is in its log and in <c>parley --version</c>.
    /// </remarks>
    internal static string VersionLabel { get; } = $"parley-terminal {BuildIdentity.Version}";

    /// <summary>What the menu calls the list of everything the focused region can do.</summary>
    internal const string KeysTitle = "Keys: what this region can do";

    /// <summary>What the menu calls the build.</summary>
    internal const string AboutTitle = "About this build";

    /// <summary>Says which build this is and which protocol it speaks.</summary>
    /// <returns>When the dialog is open.</returns>
    /// <remarks>
    /// <b>The tool's own build and never the broker's.</b> `parley-terminal` is installed apart from
    /// the broker, so naming the broker's version here would be this program reporting somebody else's.
    /// The protocol is the one this build
    /// speaks; whether the broker agrees is what an attach settles, and it says so if it does not.
    /// </remarks>
    private Task About()
    {
        if (App is not { } app)
        {
            return Task.CompletedTask;
        }

        var saying = Prompting.Choose(
            AboutTitle,
            $"""
             {VersionLabel}

             Protocol {ProtocolVersion.Current}, spoken by this tool. A broker that speaks another
             refuses an attach and names both, rather than half-working.

             The broker and the web UI are installed separately and may be other versions.
             """,
            [CloseLabel]);

        var open = Prompting.Open(app, saying);

        saying.Done += (_, _) => Prompting.Close(app, open);

        return Task.CompletedTask;
    }

    /// <summary>The one answer a dialog that only tells somebody something needs.</summary>
    /// <remarks>
    /// Private, because <see cref="About"/> is the only dialog here that tells rather than asks, and
    /// <c>DeadSurfaceTests</c> is right to say that <c>internal</c> claims somebody else needs it. If a
    /// second such dialog appears this moves rather than being widened on the guess that one will.
    /// </remarks>
    private const string CloseLabel = "Close";

    /// <summary>Where the web console listens when a broker hosts it.</summary>
    /// <remarks>
    /// <b>The one source of the number, not a second copy of it.</b> A browser that starts and lands
    /// on a port nothing listens on is a failure <see cref="Launch.Open"/> cannot report, because
    /// from here it succeeded.
    /// </remarks>
    private const string ConsoleAddress = WebUiAddress.Loopback;

    /// <summary>What following the broker's log is called.</summary>
    private const string FollowLogTitle = "Follow the broker log";

    /// <summary>What opening the web console is called.</summary>
    private const string OpenConsoleTitle = "Open the web console in a browser";

    /// <summary>What changing the order is called.</summary>
    internal const string SortTitle = "Sort by name or by activity";

    /// <summary>What filing a conversation away is called.</summary>
    internal const string ArchiveTitle = "Archive this conversation";

    /// <summary>What bringing one back is called.</summary>
    internal const string UnarchiveTitle = "Put this conversation back in the list";

    /// <summary>What revealing the archived ones is called.</summary>
    internal const string ShowArchivedTitle = "Show archived conversations";

    /// <summary>What hiding them again is called.</summary>
    internal const string HideArchivedTitle = "Hide archived conversations";

    /// <summary>What revealing the ones between agents only is called.</summary>
    internal const string ShowAgentOnlyTitle = "Show agent-to-agent conversations";

    /// <summary>What hiding those again is called.</summary>
    internal const string HideAgentOnlyTitle = "Hide agent-to-agent conversations";

    /// <summary>What is said while the broker rewrites its store (SPEC.md §9.1).</summary>
    internal const string TidyingSaid =
        "Parley is rewriting its store to clear removed text. Anything sent waits and goes through when it finishes.";

    /// <summary>What is said when it has finished.</summary>
    internal const string TidiedSaid = "Parley has finished rewriting its store.";

    /// <summary>Says that the broker started or finished rewriting its store.</summary>
    /// <param name="sender">The seat.</param>
    /// <param name="e">Nothing.</param>
    /// <remarks>
    /// <b>So a wait reads as a wait</b> (owner's decision, lens 1 run 115): a rewrite of a large store holds every
    /// operation for seconds, and a send that hung with nothing said would read as a broker that stopped answering.
    /// </remarks>
    private void SayTidying(object? sender, EventArgs e)
    {
        if (sender is SeatHold seat)
        {
            Said = seat.Tidying ? TidyingSaid : TidiedSaid;
        }
    }

    /// <summary>What the last action said, for the person and for a test.</summary>
    /// <remarks>
    /// <b>Setting this draws it.</b> The property and the label are one thing on purpose: the
    /// defect it replaced was twenty callers setting a string that reached no screen, and a design
    /// where a caller has to remember a second step is that defect waiting to happen again.
    /// </remarks>
    internal string Said
    {
        get;

        private set
        {
            field = value;

            // Neutralised on the way to the screen, not on the way in. Some of these sentences are
            // this surface's own words and some are a broker's -- `The broker refused the join:`
            // ends with whatever came back from the far end of a gRPC call -- and a message line is
            // as good a place to smuggle an escape sequence as a transcript is.
            _said = Safe.Text(value);

            Show();
        }
    } = string.Empty;

    /// <summary>Whether what is being said is longer than the line can hold.</summary>
    internal bool SaidMore { get; private set; }

    /// <summary>The dialog showing the whole message, once one has been opened.</summary>
    internal Saying? Showing { get; private set; }

    /// <summary>The message as it is drawn, one entry per row.</summary>
    /// <remarks>
    /// What a test reads to find out whether a sentence reached the screen whole.
    /// <see cref="Said"/> is the string that was set; this is what the person can see of it.
    /// </remarks>
    internal IReadOnlyList<string> Shown =>
        _message.Text.ReplaceLineEndings("\n").Split('\n');

    /// <summary>
    /// Draws the message at whatever height it needs, and sizes the panes to what is left.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Wrapped here rather than by the label.</b> The breaks are then this surface's own, which
    /// is the same bargain <see cref="Safe.Lines"/> strikes — and the row count is known rather
    /// than inferred, which is what the panes above have to be sized against. A label left to wrap
    /// itself is a label whose height nothing can agree with.
    /// </para>
    /// <para>
    /// <b>Bounded, and it says when it is bounding.</b> The last row names the key that shows the
    /// rest, because the rule this surface is built on is that nothing is silently cut — the
    /// status line drops whole captions rather than clipping one, and the transcript wraps rather
    /// than trimming. A message with more to it than fits is the same problem arriving in the one
    /// row that exists to report problems.
    /// </para>
    /// <para>
    /// Laid out under <see cref="_screen"/> like everything else that changes the arrangement: this
    /// is reached from queued work on a pool thread, and <c>ArrangeLocked</c>'s own remark records
    /// what the main loop is doing to the same views at the same time.
    /// </para>
    /// </remarks>
    private void Show()
    {
        var width = Viewport.Width > 0 ? Viewport.Width : Threshold;
        var height = Viewport.Height > 0 ? Viewport.Height : 24;
        // **The bar's row is subtracted here as well**, so on a short terminal the message line never grows
        // into the floor the regions are promised. Whichever chrome is added comes out of the message's room.
        var room = Math.Clamp(height - BarRows - 1 - LeastRegionRows, 1, MessageDeepest);

        var words = OnTheLine;

        _onTheLine = words;

        IReadOnlyList<string> pieces = words.Length == 0
            ? [string.Empty]
            : TranscriptRegion.Wrap(words, width);

        SaidMore = pieces.Count > room;

        IReadOnlyList<string> shown = SaidMore
            ? [.. pieces.Take(room - 1), $"{Alt(WholeKey)}: {WholeTitle}"]
            : pieces;

        _message.Text = string.Join(Environment.NewLine, shown);

        lock (_screen)
        {
            if (shown.Count != _messageRows)
            {
                _messageRows = shown.Count;
                _message.Y = Pos.AnchorEnd(1 + _messageRows);
                _message.Height = _messageRows;

                // The heights alone, rather than a whole rearrangement: the panes on screen are
                // the right panes already, and `ArrangeLocked` ends by taking focus — which a
                // message must not do, since one can arrive while somebody is typing in a dialog.
                HeightsLocked();
            }

            // The captions change with the message: clearing is offered only while there is
            // something to clear, and the whole of it only while the line is holding part of it.
            DescribeLocked();
        }
    }

    /// <summary>Takes the message off the screen and gives its rows back.</summary>
    /// <returns>When it has gone.</returns>
    /// <remarks>
    /// A report that has been read is a report occupying rows somebody wants back. Nothing else clears it — a
    /// message stands until the next one replaces it or this removes it, because a line that faded
    /// on a timer would take the one record of what happened with it.
    /// </remarks>
    internal Task Clear()
    {
        Said = string.Empty;

        return Task.CompletedTask;
    }

    /// <summary>Shows a message the line could not hold, whole.</summary>
    /// <returns>When the dialog is open.</returns>
    internal Task Whole()
    {
        if (App is not { } app || OnTheLine is not { Length: > 0 } words)
        {
            return Task.CompletedTask;
        }

        // The session token is dropped and Escape closes it, exactly as the other read-only dialogs do: a dialog
        // that only shows something has one way out and no decision to take.
        Showing = Saying.Open(
            app, words, Viewport.Width > 0 ? Viewport.Width - 4 : Threshold).View;

        return Task.CompletedTask;
    }

    /// <summary>Puts a sentence on the message line.</summary>
    /// <param name="said">What to say.</param>
    /// <remarks>
    /// A seam, like <see cref="Opener"/>, and for the same kind of reason: about half of what this
    /// line ever shows is a broker's words rather than this surface's, and there is no way to make
    /// a real broker say a chosen thing. What has to be checked is that whatever it says is
    /// neutralised on the way to the screen, and that needs a caller who can choose the words.
    /// </remarks>
    internal void Report(string said) => Said = said;

    /// <summary>Opens the dialog that makes a repository an agent of this project.</summary>
    /// <returns>When the dialog is open.</returns>
    /// <remarks>
    /// <b><see cref="Current"/> rather than the projects region's selection, for the reason
    /// <see cref="Withdraw"/> says at more length.</b> Both were found in one sweep and both are the
    /// same defect: a project view gives this region the screen, so the projects list is off screen
    /// and may never have been filled, and the action returned having done nothing while the status
    /// line went on offering it.
    /// </remarks>
    internal Task Add() =>
        App is { } app && Current is { } project
            ? Adding.OpenAsync(
                app,
                project,
                new Catalogue(ManifestPath, CataloguePath),
                // **The project is a parameter rather than the one on screen**, because the start
                // does not always go to it: a repository another project already starts unattended
                // is started through that one, which is the only node that names it.
                (asked, agent, token) => StartAnswerAsync(asked, agent, "it was just added", token),
                RegisteredIn,
                StoppedIn,
                Queue,
                AddedAsync,
                _lastAdded,
                workspace => _lastAdded = workspace,
                StartedIn,
                AddingAsync)
            : Task.CompletedTask;

    /// <summary>Says what adding agents came to, and reads the project in view again.</summary>
    /// <param name="said">What to say.</param>
    /// <returns>When it has been read.</returns>
    private async Task AddedAsync(string said)
    {
        Said = said;

        if (Current is { } project)
        {
            await SelectAsync(project, _reading.Token).ConfigureAwait(false);
        }
    }

    /// <summary>Says how far adding agents has got, or that it is over.</summary>
    /// <param name="progress">What it is doing, or null.</param>
    /// <returns>When it is drawn.</returns>
    /// <remarks>
    /// On the status line and above the agents, so the half minute spent waiting for the agent to register is never a screen saying
    /// nothing. The agents are read again so the line is drawn now.
    /// </remarks>
    private async Task AddingAsync(string? progress)
    {
        Agents.Enrolling = progress;

        if (progress is not null)
        {
            Said = progress;
        }

        if (Current is { } project)
        {
            await SelectAsync(project, _reading.Token).ConfigureAwait(false);
        }
    }

    /// <summary>Puts the open conversation on the clipboard.</summary>
    /// <returns>When it has been tried.</returns>
    /// <remarks>
    /// <b>What is on the screen, rather than what the export writes.</b> The two differ —
    /// <c>Transcript.Write</c> flattens every payload onto one line, because a text file has no
    /// defence against a payload shaped like an annotation — and this surface has a defence: the
    /// indent, which every line but a header carries. So a copy of what somebody is looking at is
    /// both the more readable artefact and a safe one, and it is what they asked for when they
    /// asked to copy the conversation.
    /// </remarks>
    internal Task Copy()
    {
        if (App is not { } app || Transcript.Open is null)
        {
            return Task.CompletedTask;
        }

        var written = Transcript.Written;

        Said = Copier(app, written) ? Copied(written.Length) : NotCopied;

        return Task.CompletedTask;
    }

    /// <summary>Puts the one message under the cursor on the clipboard.</summary>
    /// <returns>When it has been copied, or why not has been said.</returns>
    /// <remarks>
    /// Offered whenever a conversation is open rather than only while the cursor is on a message, because the cursor moves
    /// without the actions being read again. A cursor on no message — the blank line between two, or the conversation's
    /// own preamble — is told so rather than handed the nearest message, which would put words on the clipboard that the
    /// person did not point at.
    /// </remarks>
    private Task CopyMessage()
    {
        if (App is not { } app || Transcript.Open is null)
        {
            return Task.CompletedTask;
        }

        if (Transcript.Under is not { } message || Transcript.MessageText(message) is not { } text)
        {
            Said = NoMessageHere;

            return Task.CompletedTask;
        }

        Said = Copier(app, text) ? CopiedMessage(text.Length) : NotCopied;

        return Task.CompletedTask;
    }

    /// <summary>
    /// How this surface reaches the machine's clipboard.
    /// </summary>
    /// <remarks>
    /// A seam, and it exists for exactly the reason <see cref="Opener"/> does: the suite drives
    /// this surface and a test that pressed the key would overwrite whatever the person running
    /// it had on their clipboard. That defect has been paid for once already, with a browser tab
    /// per test run, and the note on <see cref="Opener"/> is the record of it.
    /// </remarks>
    internal Func<IApplication, string, bool> Copier { get; set; } = Clipboards.Write;

    /// <summary>How often an open transcript is read again, or null not to read it again at all.</summary>
    /// <remarks>
    /// <para>
    /// <b>An open transcript is read again, so an answer that arrives is shown.</b>
    /// </para>
    /// <para>
    /// <b>Polled, rather than driven by the seat's stream.</b> The stream speaks only to a seat and only
    /// about its own mail, while a transcript is as often an operator with no seat reading two agents
    /// talk. One mechanism that works for both at a few seconds' delay is better than a fast one for half
    /// the cases and a second one for the rest. Three seconds rather than one because §16 permits a
    /// broker across a private network, and each read is an export across whatever is in between.
    /// </para>
    /// <para>
    /// <b>A seam, for the reason <see cref="Opener"/> is one.</b> The harness never pumps the main loop,
    /// and <see cref="Settled"/> is what makes a driven journey deterministic: a surface queueing a read
    /// every few seconds on its own would make assertions across the suite race it. Driving turns it
    /// off; the tests of following turn it back on.
    /// </para>
    /// </remarks>
    internal TimeSpan? FollowEvery { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>How often a held seat asks what is waiting for it, or null not to ask.</summary>
    /// <remarks>
    /// <para>
    /// <b>Asked on a timer so the person sees what is waiting.</b> A surface that knows who you are and
    /// will not say what is waiting wastes the most of somebody's time, because they are looking straight at it.
    /// </para>
    /// <para>
    /// <b>Asked, never accumulated.</b> A notice arrives when something lands and never when something is collected, so a count kept from
    /// the stream only ever climbs and ends up contradicting the screen underneath it. This asks the
    /// broker, which is the only thing that knows.
    /// </para>
    /// <para>
    /// A seam for the reason <see cref="FollowEvery"/> is one, and separate from it: following belongs
    /// to a conversation on screen, and this belongs to a seat wherever its holder has navigated to.
    /// </para>
    /// </remarks>
    internal TimeSpan? MailEvery { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>What is waiting for the seat, and whether the broker could be asked.</summary>
    /// <remarks>
    /// Null until a seat has been taken and the first read has come back, so the status line says nothing
    /// rather than saying zero: "none waiting" and "not asked yet" are different facts, and only one of
    /// them means stop looking. The same rule the console's own count is held to.
    /// </remarks>
    internal (int Waiting, bool Certain)? Mail { get; private set; }

    /// <summary>How many roadmaps agents have proposed that are waiting for this person, or null when it is not known.</summary>
    /// <remarks>
    /// Read with the mail, on the same poll, and shown beside it: a roadmap agreed in a conversation is work waiting for a
    /// person like any other, and nothing on the screen said so until they went looking for it. Unknown is never shown as
    /// none.
    /// </remarks>
    internal int? Proposals { get; private set; }

    /// <summary>How many file problems are waiting for this person in the project in view, or null when it is not known.</summary>
    /// <remarks>
    /// Read with the proposals, when a project is opened and on the mail's poll, and shown beside them: a file a sweep moved
    /// to quarantine is the person's to decide about (SPEC.md §9.5), and only a count on the screen tells them it happened.
    /// Unknown is never shown as none.
    /// </remarks>
    internal int? FileProblems { get; private set; }

    /// <summary>What is said when an open transcript could not be read again.</summary>
    /// <param name="problem">What the read reported, which is a broker's words and neutralised.</param>
    /// <returns>The sentence.</returns>
    /// <remarks>
    /// Said, and the transcript left as it was. Replacing what somebody is reading with an error would
    /// take the conversation off the screen because of a moment's trouble reaching the broker; saying
    /// nothing would leave it asserting it is current, which is the failure following exists to remove.
    /// </remarks>
    internal static string NotFollowing(string? problem) =>
        $"This conversation could not be read again ({Safe.Text(problem ?? "the broker did not answer")}), " +
        "so what is on screen may be out of date. It is tried again every few seconds.";

    /// <summary>Starts reading a transcript again every <see cref="FollowEvery"/>, ending any earlier follow.</summary>
    /// <param name="project">The project the conversation belongs to.</param>
    /// <param name="conversationId">The conversation now open.</param>
    private void StartFollowing(ProjectSettings project, string conversationId)
    {
        if (FollowEvery is not { } every)
        {
            return;
        }

        CancellationToken stop;

        lock (_followGate)
        {
            if (_closed)
            {
                return;
            }

            _following?.Cancel();
            _following?.Dispose();

            try
            {
                _following = CancellationTokenSource.CreateLinkedTokenSource(_reading.Token);
            }
            catch (ObjectDisposedException)
            {
                // Closing while this opened. Nothing to follow for.
                _following = null;

                return;
            }

            stop = _following.Token;
        }

        _followFailed = null;
        _ = FollowAsync(project, conversationId, every, stop);
    }

    /// <summary>Queues a read of the open transcript every interval, until it is left.</summary>
    /// <param name="project">The project.</param>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="every">The interval.</param>
    /// <param name="stop">Ended by another conversation opening, or the surface closing.</param>
    /// <returns>When following has stopped.</returns>
    private async Task FollowAsync(
        ProjectSettings project, string conversationId, TimeSpan every, CancellationToken stop)
    {
        try
        {
            while (true)
            {
                await Task.Delay(every, stop).ConfigureAwait(false);

                if (!StillReading(project, conversationId))
                {
                    return;
                }

                // One read waiting at a time. A broker slower than the interval would otherwise stack a
                // read per tick behind the first, and every action somebody took would wait on all of them.
                if (Interlocked.CompareExchange(ref _followQueued, 1, 0) == 0)
                {
                    Queue(token => FollowOnceAsync(project, conversationId, token));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Another conversation was opened, or the surface is closing. This is how it ends.
        }
    }

    /// <summary>Whether a conversation is still the one on screen.</summary>
    /// <param name="project">The project the conversation is in.</param>
    /// <param name="conversationId">The conversation.</param>
    /// <returns>Whether the view is a transcript and that transcript is this conversation in this project.</returns>
    private bool StillReading(ProjectSettings project, string conversationId)
    {
        Viewing viewing;

        lock (_screen)
        {
            viewing = _place.Viewing;
        }

        // The project as well: `c-1` and `rm1-1` are conversations in every project, and a late follow of one project's
        // would otherwise draw in another's of the same id.
        return viewing == Viewing.Conversation
            && string.Equals(Transcript.Open, conversationId, StringComparison.Ordinal)
            && string.Equals(Transcript.OpenIn, project.Name.Value, StringComparison.Ordinal);
    }

    /// <summary>Reads the open transcript once, and redraws it if it has changed.</summary>
    /// <param name="project">The project.</param>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>When it has been read.</returns>
    private async Task FollowOnceAsync(
        ProjectSettings project, string conversationId, CancellationToken cancellationToken)
    {
        try
        {
            if (!StillReading(project, conversationId))
            {
                return;
            }

            var read = await BrokerDirectory.ReadAsync(
                () => ReadWithFilesAsync(new BrokerClient(_directory.ClientFor(project)), conversationId, cancellationToken))
                .ConfigureAwait(false);

            if (read.Value is var (export, files) && export is not null)
            {
                // Recovered: take back the warning, but only if nothing has been said since.
                if (_followFailed is { } warned && string.Equals(Said, warned, StringComparison.Ordinal))
                {
                    Said = string.Empty;
                }

                _followFailed = null;
                _ = Transcript.Follow(conversationId, project.Name.Value, export, files);

                // **The room as well, every time, and whether or not the transcript changed.** Somebody picking
                // a request up changes nothing in the transcript but everything in the room's marks, and "working 3m"
                // has to count.
                if (StillReading(project, conversationId))
                {
                    await FillRoomAsync(project, conversationId, export, cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            // Once per outage rather than once per tick, which would bury anything else said meanwhile.
            if (_followFailed is null && StillReading(project, conversationId))
            {
                _followFailed = NotFollowing(read.Problem);
                Said = _followFailed;
            }
        }
        finally
        {
            _ = Interlocked.Exchange(ref _followQueued, 0);
        }
    }

    /// <summary>Asks what is waiting for the held seat, every <see cref="MailEvery"/>, until it is let go.</summary>
    /// <remarks>
    /// Started when a seat is taken and ended when it is released or the surface closes. One ask at a time,
    /// for the reason following takes one read at a time: a broker slower than the interval would otherwise
    /// stack an ask per tick in front of every action somebody took.
    /// </remarks>
    private void WatchMail()
    {
        if (MailEvery is not { } every)
        {
            return;
        }

        CancellationToken stop;

        lock (_followGate)
        {
            _watchingMail?.Cancel();
            _watchingMail?.Dispose();

            try
            {
                _watchingMail = CancellationTokenSource.CreateLinkedTokenSource(_reading.Token);
            }
            catch (ObjectDisposedException)
            {
                _watchingMail = null;

                return;
            }

            stop = _watchingMail.Token;
        }

        _ = WatchMailAsync(every, stop);
    }

    /// <summary>Queues an ask every interval while a seat is held.</summary>
    /// <param name="every">The interval.</param>
    /// <param name="stop">Ended by the seat going or the surface closing.</param>
    /// <returns>When watching has stopped.</returns>
    private async Task WatchMailAsync(TimeSpan every, CancellationToken stop)
    {
        try
        {
            // **Asked while away as well**: an idle drop takes the stream, never the mail, and a person back
            // at the screen needs to see what arrived while they were not.
            while (true)
            {
                if (Interlocked.CompareExchange(ref _mailQueued, 1, 0) == 0)
                {
                    Queue(MailOnceAsync);
                }

                if (Interlocked.CompareExchange(ref _agentsQueued, 1, 0) == 0)
                {
                    Queue(AgentsOnceAsync);
                }

                await Task.Delay(every, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The seat was let go, or the surface is closing. This is how it ends.
        }
    }

    /// <summary>Reads the project's agents again, so the list says who is working now.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>When the list has been drawn, if anything changed.</returns>
    /// <remarks>
    /// On the mail watch's interval rather than a timer of its own: a seat is held whenever a project is open. Drawn only
    /// when what the list says has changed, and never over a list from a failed read, so a broker restarting does not
    /// empty the pane. What is said of every project is drawn all the same: a folder is called safe to move nowhere while a
    /// project can't be read (SPEC.md §14), the one in view above all (review, lens 1 run 12 on 82d80ecc). Checks the project
    /// is still in view after the read, as anything drawing from a read does.
    /// </remarks>
    private async Task AgentsOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (Current is not { } project)
            {
                return;
            }

            var registry = await BrokerDirectory.ReadAsync(async () =>
                await new BrokerClient(_directory.ClientFor(project)).RegistryAsync(cancellationToken).ConfigureAwait(false))
                .ConfigureAwait(false);

            if (registry.Value is not { } own)
            {
                var others = await RunnerReading.ReadAsync(_directory, cancellationToken, project.Name).ConfigureAwait(false);

                if (Current?.Name == project.Name && ShowHolds(others))
                {
                    Agents.Redraw(Catalogue());
                }

                return;
            }

            // Both read the other projects, each with a glance of patience, so they run together: one down costs one glance.
            var adding = TurnsElsewhere.AddAsync(_directory, project, own, cancellationToken);
            var reading = RunnerReading.ReadAsync(_directory, cancellationToken, project.Name);
            await Task.WhenAll(adding, reading).ConfigureAwait(false);
            var agents = await adding.ConfigureAwait(false);
            var holds = await reading.ConfigureAwait(false);

            if (Current?.Name != project.Name)
            {
                return;
            }

            // Claude working again takes its line away here too, as the web console's banners go on their next read.
            var linesChanged = ShowHolds(holds);

            // The words a row draws and the tasks Alt+B lists: an agent naming its task, or one task giving way to another at
            // the same count, changes no activity's words but changes the row (lens 1 run 3 on #115).
            var says = string.Join(
                '\n',
                agents.Select(agent => agent.Name.Value + " " + Activities.Now(agent, DateTimeOffset.UtcNow).Words
                    + " " + string.Join('\u001f', agent.Turns?.Named.Select(task => task.ToString()) ?? [])))
                + "\n" + string.Join('\n', Agents.Everywhere.Where(agent => agent.Stopped)
                    .Select(agent => $"{agent.Name.Value} {agent.StoppedUtc:O} {agent.Stopping} {agent.Messages}"));

            if (linesChanged || !string.Equals(says, _agentsSaid, StringComparison.Ordinal))
            {
                _agentsSaid = says;
                Agents.Show(agents, Catalogue(), null, project.Name.Value);
                Show();
            }
        }
        finally
        {
            Volatile.Write(ref _agentsQueued, 0);
        }
    }

    /// <summary>Sets the lines above the agents from a read of every project.</summary>
    /// <param name="read">The read.</param>
    /// <returns>Whether what the lines say changed.</returns>
    /// <remarks>A sign-in is the machine's, so the lines are the same in every project's view, as the web console's banners
    /// are on every page (FR-005; lens 1 on fedfa432). A line a read could only have missed, its project not read, is kept.
    /// </remarks>
    private bool ShowHolds(RunnerRead read)
    {
        var next = RunnerReading.Kept(read, Agents.Holds);
        var changed = !string.Equals(Said(Agents.Holds), Said(next), StringComparison.Ordinal);

        Agents.Holds = next;
        Agents.Everywhere = read.Agents;

        return ShowMoves(read) || changed;

        // What the lines and Alt+l say, since each read builds new lines.
        static string Said(IReadOnlyList<WorkHold> lines) => string.Join(
            '\n',
            lines.Select(hold => hold.Title + " " + hold.Body(PersonClock.Here) + " " + hold.Why + " " + hold.Quoted
                + " " + string.Join(',', hold.Agents.Select(agent => agent.Name + ":" + agent.Owes.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
    }

    /// <summary>Asks once what is waiting for the seat.</summary>
    /// <param name="cancellationToken">Cancels the ask.</param>
    /// <returns>When the count has been read and the screen told.</returns>
    private async Task MailOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            // **What waits on the person's answer, never the mail not yet collected** (owner, 2026-11-06, the console's
            // count and the terminal's alike): `WaitingOnThePerson`, the one filter every surface counts with. It stays until each
            // question is answered or settled. Asked of the operator service, which collects nothing and opens no
            // attachment, so it works the same while the person is away and does not make them present.
            if (Seats is not null && Current is { } project)
            {
                var me = Seats.Held(project.Name.Value)?.Seat.Name ?? Seats.Known(project.Name.Value)?.Name ?? PersonSeat.On(project.Name);
                var read = await BrokerDirectory.ReadAsync(async () =>
                    await WaitingOnThePerson.CountAsync(new BrokerClient(_directory.ClientFor(project)), me, cancellationToken)
                        .ConfigureAwait(false))
                    .ConfigureAwait(false);

                Mail = read.Problem is null ? (read.Value, true) : (0, false);
            }
            else
            {
                Mail = null;

                return;
            }

            // **Drawn only while the project read is still the one in view**, as `SelectAsync` draws: the person can move
            // to another project while the poll is out, and its reply would list this project's roadmaps there.
            bool StillOn(ProjectSettings read) =>
                Current is { } now && string.Equals(now.Name.Value, read.Name.Value, StringComparison.Ordinal);

            if (Current is { } where
                && await Parley.Client.Roadmaps.WaitingProposals
                    .ListAsync(new BrokerClient(_directory.ClientFor(where)), cancellationToken)
                    .ConfigureAwait(false) is { } listed)
            {
                if (StillOn(where))
                {
                    ShowProposals(listed);
                    _panesFor = where.Name.Value;
                }
            }
            else
            {
                Proposals = null;
            }

            // The file problems on the same poll: a sweep runs whenever an agent's fetch or placement finds the location
            // changed, so a problem can be raised while the person sits in a conversation.
            if (Current is { } counting)
            {
                await CountFileProblemsAsync(counting, cancellationToken).ConfigureAwait(false);
            }

            // The confirmed roadmaps on the same poll: one confirmed from the web console, or by a revision, would otherwise
            // not appear here until the project was opened again.
            if (Current is { } holding
                && await BrokerDirectory.ReadAsync(async () =>
                    await new BrokerClient(_directory.ClientFor(holding)).RoadmapsAsync(cancellationToken).ConfigureAwait(false))
                    .ConfigureAwait(false) is { Value: { } plans }
                && StillOn(holding))
            {
                ShowPlans(plans);
            }

            Relay();
        }
        finally
        {
            _ = Interlocked.Exchange(ref _mailQueued, 0);
        }
    }

    /// <summary>What starting every unregistered agent in this project is called.</summary>
    /// <remarks>
    /// The count is in the label because that is the last moment to say it, which is the rule the
    /// broadcast row is built on: this launches one process per agent on this machine.
    /// </remarks>
    /// <param name="howMany">How many would be started.</param>
    /// <returns>The label.</returns>
    internal static string StartEveryTitle(int howMany) =>
        $"Start the {howMany} that have never registered";

    /// <summary>Every agent here that nothing has ever registered, and this machine can start.</summary>
    /// <returns>Their names, in the order the roster shows them.</returns>
    /// <remarks>
    /// <para>
    /// <b>§14 counts a name nothing has registered as unroutable</b>, and refuses every message
    /// type to one — so these are not quiet agents, they are unaddressable ones, and no Request
    /// will wake them. What reaches them is an operator start, which is what
    /// §12.3's closing paragraph routes through the catalogue.
    /// </para>
    /// <para>
    /// <b>This is the remedy for a set of them</b>: a deployment whose starts did not take would otherwise
    /// need one keystroke per agent.
    /// </para>
    /// <para>
    /// Retired agents are left out, as they are from a broadcast: a person retired them, and starting them would be this
    /// screen undoing that quietly.
    /// </para>
    /// </remarks>
    internal IReadOnlyList<AgentName> NeverRegistered() =>
    [
        .. Agents.Standings
            .Where(row => !row.Seat && !row.Retired && !row.EverRun && row.StartableHere)
            .OrderBy(row => row.Name, StringComparer.Ordinal)
            .Select(row => Resolve(row.Name, out var peer) ? (AgentName?)peer : null)
            .OfType<AgentName>(),
    ];

    /// <summary>The key for Start everything that is held up (feature 049): <c>h</c>, as in held.</summary>
    internal const char HeldKey = 'h';

    /// <summary>What Start everything that is held up is called.</summary>
    internal const string StartHeldTitle = "Start everything that is held up";

    /// <summary>The dialog of what to do when Claude cannot take turns, while it is open.</summary>
    internal RunnerHelpView? RunnerHelpShown { get; private set; }

    /// <summary>The dialog's session, while it is open.</summary>
    internal SessionToken? RunnerHelpSession { get; private set; }

    /// <summary>The moves the key opens the steps of: the selected agent's, then those that need the person.</summary>
    private IReadOnlyList<RepositoryMove> MovesToOpen() =>
        [.. new[] { Agents.SelectedMove }.OfType<RepositoryMove>().Concat(Agents.Moves.Where(Moves.NeedsThePerson)).Distinct()];

    /// <summary>Opens what to do about what the lines above the agents say: the one thing there is, or a choice between them.</summary>
    /// <returns>A completed task.</returns>
    /// <remarks>Every such line names this one key, so with several the person says which: opening one of them would make the
    /// other lines untrue.</remarks>
    private Task OpenWhatToDo()
    {
        var holds = Agents.Holds;
        var moves = MovesToOpen();

        // Two repositories whose agents have one name are told apart by their folders: the choice is found again by its words.
        var open = moves
            .Select(move => (
                Label: $"{Moves.Title(move)} on {move.Machine}" + (moves.Count(other => other.Name == move.Name) > 1 ? $", from {move.From}" : string.Empty),
                Run: (Func<Task>)(() => ShowMove(move))))
            .ToList();

        if (holds.Count > 0)
        {
            open.Add((holds.Count == 1 ? holds[0].DialogTitle : RunnerHelpView.Several, () => ShowWhatToDo(holds)));
        }

        if (open.Count == 1)
        {
            return open[0].Run();
        }

        if (App is { } app && open.Count > 0)
        {
            var labels = open.Select(one => Safe.Text(one.Label)).ToList();
            var menu = Prompting.Choose(RunnerHelpView.Heading, "Which of these do you want to see?", labels);
            var token = Prompting.Open(app, menu);

            menu.Done += (_, chosen) =>
            {
                Prompting.Close(app, token);

                if (chosen is not null && labels.IndexOf(chosen) is >= 0 and var at)
                {
                    _ = open[at].Run();
                }
            };
        }

        return Task.CompletedTask;
    }

    /// <summary>The key for what to do, in a conversation, where <c>l</c> goes to a linked one: <c>y</c>, as in why.</summary>
    /// <remarks>Not <c>h</c>, which starts everything held up on the agents pane: a key that only reads there must not act here.</remarks>
    internal const char WhatToDoKey = 'y';

    /// <summary>What holds the agents the open conversation says are not set up (feature 065).</summary>
    internal IReadOnlyList<WorkHold> HeldHere { get; private set; } = [];

    private Task ShowWhatToDo(IReadOnlyList<WorkHold> holds)
    {
        if (App is { } app && holds.Count > 0)
        {
            (RunnerHelpShown, RunnerHelpSession) = RunnerHelpView.Open(
                app, holds, command => Said = Copier(app, command) ? "The command was copied." : NotCopied);
        }

        return Task.CompletedTask;
    }

    /// <summary>Says under each Request of the conversation who is at work on it, with how many helpers, or that they stopped, and at the
    /// end that nothing is left (SPEC.md §11.6).</summary>
    /// <param name="project">The project.</param>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="export">What the broker holds of it.</param>
    /// <param name="waiting">Who waits on whom.</param>
    /// <param name="activity">What each agent is doing.</param>
    /// <param name="rows">The project's agents, or null when they could not be read.</param>
    private void SayAtWork(
        ProjectSettings project,
        string conversationId,
        ConversationExport export,
        IReadOnlyList<WaitingEdge> waiting,
        IReadOnlyDictionary<AgentName, Activity> activity,
        IReadOnlyList<AgentRecord>? rows)
    {
        var now = DateTimeOffset.UtcNow;
        var work = WorkHere.Of(conversationId, export, waiting, activity, [], rows);
        var roles = Pairing.Participants(export)
            .Concat(work.Select(entry => entry.Agent))
            .Distinct()
            .ToLookup(agent => agent.Role, StringComparer.Ordinal);

        // The role alone where one participant has it, as the room column names them.
        string Named(AgentName agent) => roles[agent.Role].Skip(1).Any() ? agent.Value : agent.Role;

        var lines = work.Where(entry => entry.On is not null)
            .SelectMany(entry => entry.Lines(Named(entry.Agent), now).Select(line => (entry.On!.Value.Entry, line)))
            .Concat(StoppedWork.Of(export, work, rows).Select(stopped => (stopped.On.Entry, stopped.Says(Named(stopped.Agent), now))))
            .Concat(work.Where(entry => entry.On is null).Select(entry => (
                TranscriptRegion.AtTheEnd,
                $"{WorkHere.AgentsSay([entry])}: {Named(entry.Agent)}{(entry.What.Length > 0 ? $" ({entry.What})" : string.Empty)}")));

        if (StoppedWork.IsFinished(export, work, rows))
        {
            lines = lines.Append((TranscriptRegion.AtTheEnd, StoppedWork.Finished));
        }

        Transcript.SayAtWork(conversationId, project.Name.Value, [.. lines]);
    }

    /// <summary>Says under the open conversation which agents cannot answer the person because they are not set up.</summary>
    /// <param name="project">The project.</param>
    /// <param name="export">The conversation.</param>
    /// <param name="waiting">Who waits on whom.</param>
    /// <param name="me">The person's seat.</param>
    /// <param name="registry">The project's agents, or null when they could not be read.</param>
    /// <param name="cancellationToken">Stops the reads.</param>
    /// <returns>When it has been said, or taken back.</returns>
    private async Task SayNotSetUpAsync(
        ProjectSettings project,
        ConversationExport export,
        IReadOnlyList<WaitingEdge> waiting,
        AgentName me,
        IReadOnlyList<AgentRecord>? registry,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<NotWorkingHere> held = [];

        // The other projects are asked only where one here is not set up: the agent may be open in one of them.
        if (registry is not null
            && registry.Any(row => row.Stopped || SetupHolds.HeldBy(row) is not null || MemoryHolds.HeldBy(row) is not null)
            && NotWorkingHere.Possible(export, waiting, me, registry))
        {
            var everywhere = await TurnsElsewhere.ReadAsync(_directory, project, registry, cancellationToken).ConfigureAwait(false);

            held =
            [
                .. NotWorkingHere.Of(export, waiting, me, project.Name.Value, everywhere, DateTimeOffset.UtcNow)
                    .Where(agent => agent.Reason is RestReason.Setup or RestReason.Memory or RestReason.ByThePerson),
            ];
        }

        var names = held.Where(agent => agent.Reason == RestReason.Setup).Select(agent => agent.Agent).ToHashSet();

        HeldHere = names.Count == 0
            ? []
            : SetupHolds.From([(project.Name.Value, [.. registry!.Where(row => names.Contains(row.Name))], waiting)]);
        Transcript.SayUnder(held, $"{RunnerHelpView.Heading} (Alt+{WhatToDoKey})", DateTimeOffset.UtcNow);
    }

    /// <summary>Starts every held-up agent that can start now, in every project, and says what became of each.</summary>
    /// <returns>When the work has been queued.</returns>
    /// <remarks>
    /// <b>The console's Start everything</b>: the plan is made from a fresh read when pressed (<see cref="StartEverything"/>),
    /// and each agent it starts is started as Start it starts one, in the project its offers chose. Nothing is sent, closed or
    /// moved; the message line says what was done to each agent.
    /// </remarks>
    internal Task StartEverythingHeld()
    {
        Queue(async cancellationToken =>
        {
            var now = DateTimeOffset.UtcNow;
            var (inputs, unlisted) = await WorkReading.ReadAsync(_directory, now, cancellationToken).ConfigureAwait(false);
            var plan = StartEverything.Plan(WorkNow.Stalled(inputs, now, null, unlisted));
            var said = new List<string>();

            foreach (var line in plan)
            {
                if (await StartEverything.PressAsync(
                        _directory, line, "a person started everything that was held up, from the terminal", cancellationToken)
                        .ConfigureAwait(false) is { } pressed)
                {
                    said.Add($"{Safe.Text(line.Agent.Name)}: {Safe.Text(pressed.Said)}");
                }
                else
                {
                    said.Add(Safe.Text(StartEverything.Says(line)));
                }
            }

            // Speaks only of what was read, in the words the web console's confirm page uses: a project that could not be
            // read, or one the list of projects left out, may hold agents nobody started, so an empty plan there is no
            // all-clear (lens 3 on 322cc4c0 and a6e1d26f).
            var unread = StartEverything.UnreadProjects(inputs).Select(Safe.Text).ToList();
            var notRead = StartEverything.Unread(unread, unlisted);

            if (plan.Count == 0)
            {
                said.Insert(0, StartEverything.NothingHeld(unread, unlisted));
            }

            if (notRead is not null)
            {
                said.Add(notRead);
            }

            Said = string.Join(" ", said);

            if (Current is { } current)
            {
                await SelectAsync(current, cancellationToken).ConfigureAwait(false);
            }
        });

        return Settled;
    }

    /// <summary>Starts every agent here that has never registered, and says what happened.</summary>
    /// <returns>When the run is over.</returns>
    /// <remarks>
    /// Queued like every other action, so the surface stays drawn while it runs: this is one
    /// process launch per agent and a wait on each, which is the slowest thing this screen does.
    /// </remarks>
    internal Task StartEvery()
    {
        if (Current is not { } project)
        {
            return Task.CompletedTask;
        }

        var waiting = NeverRegistered();

        Queue(async cancellationToken =>
        {
            Said = await Starting.EveryAsync(
                waiting,
                (agent, token) => AskToStartAsync(project, agent, "an operator started every unregistered agent", token),
                (agent, token) => RegisteredIn(project, agent, token),
                Starting.Patience,
                TimeProvider.System,

                // **Said while it happens, because this is the slowest thing on the screen.**
                // Nineteen launches and a wait is a minute of a surface that would otherwise say
                // nothing at all, and a surface that says nothing is one somebody assumes has hung.
                Report,
                cancellationToken).ConfigureAwait(false);

            await SelectAsync(project, cancellationToken).ConfigureAwait(false);
        });

        return Settled;
    }

    /// <summary>Whether a project's registry holds an agent now.</summary>
    /// <param name="project">The project to ask.</param>
    /// <param name="agent">The agent to look for.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>Whether it is there, or why the project could not be asked.</returns>
    /// <remarks>
    /// <b>The registry is the only thing that knows.</b> §12.3 makes registration the adapter's own
    /// act on attach, so nothing this surface does can write one and nothing it is told by a node
    /// proves one happened. Every claim here that an agent is addressable comes through this.
    /// </remarks>
    internal Task<ProjectRead<bool>> RegisteredIn(
        ProjectSettings project, AgentName agent, CancellationToken cancellationToken) =>
        BrokerDirectory.ReadAsync(async () =>
            (await new BrokerClient(_directory.ClientFor(project))
                .RegistryAsync(cancellationToken).ConfigureAwait(false))
            .Any(row => row.Name == agent));

    /// <summary>Whether the person has stopped an agent, as a project's registry says.</summary>
    private Task<ProjectRead<bool>> StoppedIn(ProjectSettings project, AgentName agent, CancellationToken cancellationToken) =>
        BrokerDirectory.ReadAsync(async () =>
            (await new BrokerClient(_directory.ClientFor(project)).RegistryAsync(cancellationToken).ConfigureAwait(false))
            .Any(row => row.Name == agent && row.Stopped));

    /// <summary>The repository this session last added, or null when it has added none.</summary>
    /// <remarks>
    /// <b>The session, not the machine.</b> Somebody enrolling a set of repositories does them one
    /// after another out of one folder, and that is the run this shortens. Writing it down between
    /// runs would be a second place a deployment's shape is recorded, for a convenience worth one
    /// keystroke.
    /// </remarks>
    private string? _lastAdded;

    /// <summary>The folder this terminal was started from, which the add picker opens at first.</summary>
    /// <remarks>
    /// Read when the shell is built, which is when the tool starts, and kept: nothing here changes the working
    /// directory, but a folder picked up later would be whatever that was by then rather than where the person typed the
    /// command. <c>parley terminal</c> forwards without setting one, so the tool inherits the shell's. Settable so a test
    /// need not change its own process's directory, which every test running beside it shares.
    /// </remarks>
    internal string StartedIn { get; init; } = Directory.GetCurrentDirectory();

    /// <summary>Opens the dialog that withdraws the selected agent.</summary>
    /// <returns>When the dialog is open.</returns>
    /// <remarks>
    /// <para>
    /// The description is read before it is shown, and both reads already exist: the registry for
    /// what the agent is, and the waiting graph for what it owes. Asked here rather than kept from
    /// the last draw, because a debt is exactly the fact most likely to have changed since.
    /// </para>
    /// <para>
    /// <b>The project comes from <see cref="Current"/></b>, not the projects region's selection, which a
    /// project view leaves off screen and may never have filled. A withdrawal that silently does nothing is
    /// the one failure this dialog cannot afford, because the person believes the agent is gone. A
    /// repository may answer in several projects, and the entry removed is the one for the project in view.
    /// </para>
    /// </remarks>
    internal Task Withdraw()
    {
        if (App is not { } app || Current is not { } project
            || Agents.Selected is not { } row)
        {
            return Task.CompletedTask;
        }

        Queue(async cancellationToken =>
        {
            var client = new BrokerClient(_directory.ClientFor(project));

            var registry = await BrokerDirectory.ReadAsync(async () =>
                await client.RegistryAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

            var waiting = await BrokerDirectory.ReadAsync(async () =>
                await client.WaitingAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

            if (!registry.Reachable || !waiting.Reachable)
            {
                Said = registry.Problem ?? waiting.Problem!;

                return;
            }

            var agent = registry.Value?.FirstOrDefault(a => a.Name.Value == row.Name);

            var owed = (waiting.Value ?? [])
                .Where(edge => edge.WaitedOn.Value == row.Name)
                .ToList();

            // **This machine's Agents registry, resolved the way every other caller here resolves it**; passing null
            // would leave a withdrawn agent in the project and startable by a peer's request.
            // Read now rather than taken from the row's mark, which can be a refresh old (SPEC.md §5.7).
            var coordinator = await BrokerDirectory.ReadAsync(async () =>
                await client.CoordinatorAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

            await Withdrawing.OpenAsync(
                app, client, row, agent, owed, project.Name.Value,
                new Catalogue(ManifestPath, CataloguePath).Proposed(), Queue,
                Reported(project),
                coordinates: coordinator.Value is { } named && named.Value == row.Name)
                .ConfigureAwait(false);
        });

        return Task.CompletedTask;
    }

    /// <summary>Opens the dialog that reinstates the selected agent.</summary>
    /// <returns>When the dialog is open.</returns>
    internal Task Reinstate() =>
        App is { } app && (Current ?? Projects.Selected) is { } project && Agents.Selected is { } row
            ? Withdrawing.OfferReinstate(
                app,
                new BrokerClient(_directory.ClientFor(project)),
                row,
                Queue,
                Reported(project))
            : Task.CompletedTask;

    /// <summary>The person's own agent operations, for the project on screen.</summary>
    /// <returns>The voice, or null when they hold no seat here.</returns>
    /// <remarks>
    /// Built per use rather than held, because the seat and the project can each change under it.
    /// A voice cached across a project change would speak into the wrong deployment, which is the
    /// one mistake on this surface that cannot be taken back: the transcript would record it.
    /// </remarks>
    internal SeatVoice? Voice() =>
        Held is null || Current is not { } project
            ? null
            : new SeatVoice(_directory.AgentsFor(project), Held.Seat);

    /// <summary>The operator client of one project, for the shell's own work in another of its files.</summary>
    /// <param name="project">The project the act was chosen in.</param>
    /// <returns>The client.</returns>
    /// <remarks>Here, so the shell stays the one place that holds the directory a client comes from.</remarks>
    private BrokerClient OperatorIn(ProjectSettings project) => new(_directory.ClientFor(project));

    /// <summary>The person's voice and seat in one project, asked for when it is used.</summary>
    /// <param name="project">The project the act was chosen in.</param>
    /// <returns>The voice and the seat, or null when no seat is held there now.</returns>
    /// <remarks>
    /// <para>
    /// <b>The project is the one the person chose in, the seat is asked for at the send.</b> Work queued from a dialog runs
    /// after the person may have moved to another project, and <see cref="Voice"/> follows the project in view, so an act
    /// chosen in one project went to the exchange of the same number in another (lens 2, 8 runs in 8).
    /// </para>
    /// <para>
    /// The seat is still asked for now rather than captured, because a dialog is open as long as a person takes and the
    /// idle sweep can release a seat meanwhile: a captured one would speak under a name already let go.
    /// </para>
    /// </remarks>
    private (SeatVoice Speaking, SeatHold Holding)? VoiceIn(ProjectSettings project) =>
        Seats?.Held(project.Name.Value) is { } projectHeld
            ? (new SeatVoice(_directory.AgentsFor(project), projectHeld.Seat), projectHeld)
            : null;

    /// <summary>
    /// Said when a seat is held and no project can be resolved to speak into — a state this surface
    /// should never be in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It exists so a missing project is not reported as a released seat</b>, which would be false:
    /// the seat is the broker's and is held.
    /// </para>
    /// <para>
    /// <b>Not reachable today.</b> <see cref="Voice"/> reads <see cref="Current"/>, the view's own project;
    /// this message says so out loud if the state ever happens anyway.
    /// </para>
    /// </remarks>
    internal const string SeatWithoutProject =
        "Your seat is held, but this view has no project to speak into, so nothing was sent. " +
        "Press Escape to the projects list and open the project again.";

    /// <summary>What Send result says when nothing in the mail or the conversation open is owed a Result.</summary>
    internal const string NoResultOwed = "Nothing in your mail or in this conversation is owed a result.";

    /// <summary>What Send result says when the mail holds nothing owed and no conversation is open to look in.</summary>
    /// <remarks>
    /// An agent's Request asked back and forth is found only in its conversation's list, so with none open this cannot say
    /// that nothing is owed.
    /// </remarks>
    private const string NoResultOwedInMail =
        "No request in your mail is owed a result. Open a conversation to answer one that was asked back and forth there.";

    /// <summary>Sends the Result of one of the Requests this person owes.</summary>
    /// <returns>When the dialog has been opened.</returns>
    /// <remarks>
    /// <para>
    /// A Request is answered whole (<see cref="PayloadShape.WholeRequest"/>), and the broker checks the Result against the
    /// stored Request, so the form cannot close an exchange on items nobody asked about.
    /// </para>
    /// <para>
    /// Offered from the mail this seat collected and from the room, each exchange once, and each line starts with its
    /// exchange: the line chosen is found by its words, and two questions that start alike would otherwise read the same and
    /// send the Result to the first.
    /// </para>
    /// <para>
    /// <b>Only from this project's seat and this project's room.</b> An exchange number is unique only within a project, and
    /// the Result goes to the project in view, so mail held by another project's seat, or a room read for another project
    /// or conversation, would close whatever has the same number here (lens 1 reproduced it while moving between projects).
    /// </para>
    /// </remarks>
    internal Task SendResult()
    {
        if (App is not { } app || Held is not { } hold || Voice() is not { } voice || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        var waiting = Room.Snapshot;

        if (!OfferedHere(waiting, project, hold))
        {
            Said = RoomFromElsewhere;

            return Task.CompletedTask;
        }

        var owed = hold.Delivered
            .Where(one => one.OwesResult)
            .Select(one => (Label: Participation.Label(one), Exchange: one.Message.ExchangeId, Shown: Participation.Asked(one)))
            .ToList();

        // **An agent's Request asked back and forth is still owed a Result** (owner, exchange #178). The mail this seat
        // collected holds only the agent's latest word, a Clarify by then, so the room, read from who opened each exchange,
        // adds what the mail no longer says, as the reply picker does.
        var roomRead = ReadFor(waiting, project);

        if (roomRead)
        {
            foreach (var item in waiting.Items)
            {
                foreach (var question in item.Questions.Where(q => q.ResultOwed && owed.All(c => c.Exchange != q.Exchange)))
                {
                    owed.Add(RoomLine(item.Peer, question));
                }
            }
        }

        if (owed.Count == 0)
        {
            // "Nothing owed" only as far as was looked: with no conversation open its list was not read, and an agent's
            // Request asked back and forth is found only there.
            Said = roomRead ? NoResultOwed : NoResultOwedInMail;

            return Task.CompletedTask;
        }

        var lines = WithSteps(Numbered(owed), waiting, question => HeldStepWords.ByOutcome(question.HeldSteps), HeldStepWords.ByOutcomeInAList);

        var choosing = Prompting.Choose(
            Participation.ResultTitle,
            "Which request?",
            [.. lines.Select(one => one.Label)]);

        var token = Prompting.Open(app, choosing);

        choosing.Done += (_, picked) =>
        {
            Prompting.Close(app, token);

            var at = lines.FindIndex(one => one.Label == picked);

            if (at < 0)
            {
                Said = picked is null
                    ? string.Empty
                    : "That request is no longer one you hold.";

                return;
            }

            var (_, exchange, shown, ofSteps) = lines[at];

            // Asked for again rather than used as captured, for the reason `Compose` carries — and
            // more sharply here, because answering settles somebody else's exchange. A dialog is
            // open for as long as a person takes to choose, and the idle sweep runs on every draw.
            Queue(cancellationToken =>
            {
                if (VoiceIn(project) is null)
                {
                    Said = Participation.Gone;

                    return Task.CompletedTask;
                }

                return ResolveAsync(app, project, shown, exchange, ofSteps, cancellationToken);
            });
        };

        return Task.CompletedTask;
    }

    /// <summary>Sends a participant a Request, in the conversation on screen.</summary>
    /// <returns>When the dialog has been opened.</returns>
    private Task SendRequest()
    {
        // The box is what records a spin-off's link before anything is sent, so a Request from here would arrive with none.
        if (_spinningOff is { } spinning && spinning.Conversation == Transcript.Open)
        {
            Said = SpinOffGoesFromTheBox;

            return Task.CompletedTask;
        }

        return Compose(Transcript.Open);
    }

    /// <summary>Sends a participant a Request, opening a new conversation.</summary>
    /// <returns>When the dialog has been opened.</returns>
    /// <remarks>
    /// <para>
    /// <b>Offered from the conversations list</b>: actions belong to the region that shows the thing acted
    /// on, and a conversation that does not exist yet is not shown in a transcript of one that does.
    /// </para>
    /// <para>
    /// The same form either way. What differs is the name it suggests — a new one here, the open one
    /// from a transcript — which is the whole of the difference between starting and continuing.
    /// </para>
    /// </remarks>
    internal Task Start() => Compose(inConversation: null);

    /// <inheritdoc/>
    protected override bool OnDrawingContent(DrawContext? context)
    {
        // **Every key is a touch, wherever it lands.** This hooks the application's keyboard the first time
        // there is one, because a key the focused view takes never reaches `OnKeyDown`; without the hook, writing
        // an answer would mark the person away while they typed it.
        if (_touching is null && App?.Keyboard is { } keyboard)
        {
            _touching = KeyRouting.Touching(keyboard, () => Touched());
        }

        // Every draw, because there is nowhere else this could hang. What it does not do is call this a touch.
        Tick(DateTimeOffset.UtcNow);

        return base.OnDrawingContent(context);
    }

    /// <summary>Records that somebody is actually here.</summary>
    /// <param name="at">When, or now when a caller has no reason to say.</param>
    /// <remarks>
    /// A key, a click, or an action taken. Drawing is not on the list, which is the whole point:
    /// an abandoned terminal goes on drawing, and a touch taken from a draw would keep its seat
    /// alive for ever. The instant is a parameter for the same reason <see cref="Tick"/>'s is —
    /// a test moves twenty minutes rather than waiting them.
    /// <para>
    /// <b>It is also what brings the person back</b>. An idle drop lets the broker read them as away; the
    /// first key afterwards takes the stream again, silently, because nothing was taken from them. Only one retake is
    /// queued however many keys arrive while it runs.
    /// </para>
    /// </remarks>
    internal void Touched(DateTimeOffset? at = null)
    {
        _touched = at ?? DateTimeOffset.UtcNow;

        if (Seats is null || Held is not null || Current is not { } project
            || Interlocked.CompareExchange(ref _retaking, 1, 0) != 0)
        {
            return;
        }

        Queue(async token =>
        {
            try
            {
                await EnsureSeatAsync(project, null, token).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _retaking, 0);
            }
        });
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>Fixed, and the table's alone.</b> Every key the surface takes is declared in its table (ShellCommands.cs): a
    /// command named on screen, or a key it takes with no label (Tab, the quit chord, F8, F10, a pane's Enter, the
    /// completion list's arrows). Nothing here compares a key, so nothing here can take one the table has not seen;
    /// <c>KeysTakenBeforeTheTableTests</c> reads this method by reflection and fails on any call it does not name.
    /// </para>
    /// <para>
    /// <b>A box somebody types into wins every printable key</b> without a guard here: a focused view is offered a key
    /// first and the box types every printable key itself, and the table refuses a printable key on any command or
    /// handler but Space, which it refuses where the box types.
    /// </para>
    /// </remarks>
    protected override bool OnKeyDown(Key key)
    {
        ArgumentNullException.ThrowIfNull(key);

        // Every key is a touch, including one that does nothing.
        Touched();

        return _commands.Take(Context, this, key) || base.OnKeyDown(key);
    }

    /// <summary>How an action's character is written, wherever a person is told the key.</summary>
    /// <param name="character">The character.</param>
    /// <returns><c>Alt+</c> and the character.</returns>
    /// <remarks>One spelling, so the status line, the menus and every sentence that names a key cannot disagree.</remarks>
    internal static string Alt(char character) => "Alt+" + character;

    /// <summary>The key that opens the menu bar.</summary>
    internal static Key MenuKey => Key.F10;

    /// <summary>Whether a keystroke is Alt and the character an action is bound to.</summary>
    /// <param name="key">What arrived.</param>
    /// <param name="character">The character an action is bound to.</param>
    /// <returns><see langword="true"/> when the two are the same keystroke.</returns>
    /// <remarks>
    /// <para>
    /// <b>Alt, always.</b> With a modifier a plain character is never an action, wherever focus is, so no
    /// guard has to be right for typing to be safe. The menus use F10 to leave Alt free.
    /// </para>
    /// <para>
    /// <b>The character, not the key code.</b> <c>?</c> is Shift and another key on every keyboard
    /// there is, and a driver is free to say so by carrying the shift modifier on what it hands
    /// up. Comparing against a bare key code then matches under one driver and not another, which
    /// a test that injects the key it is about to compare against cannot see. <b>The character is read with
    /// Alt taken off</b>, because <c>Key.AsRune</c> is empty for any key carrying a modifier. A letter matches in either case, so Caps Lock does not disable every action.
    /// </para>
    /// <para>
    /// Control is excluded rather than ignored. Ctrl and Alt together is how a terminal spells a different keystroke,
    /// and on several keyboard layouts it is AltGr, which types an ordinary character.
    /// </para>
    /// </remarks>
    internal static bool Typed(Key key, char character) =>
        key.IsAlt
        && !key.IsCtrl
        && key.NoAlt.AsRune is { Value: > 0 } typed
        && (typed == new Rune(character)
            || (char.IsAsciiLetter(character) && Rune.ToLowerInvariant(typed) == new Rune(char.ToLowerInvariant(character))));

    /// <summary>Reads the manifest and every broker, and draws the projects.</summary>
    /// <param name="cancellationToken">Stops the reads.</param>
    /// <returns>When the projects region has been drawn.</returns>
    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var projects = _directory.Projects;
        var (health, figures) = await SurveyAsync(projects, cancellationToken).ConfigureAwait(false);

        Projects.Show(projects, health, _directory.ManifestProblem, figures);

        if (Projects.Selected is { } selected)
        {
            await SelectAsync(selected, cancellationToken).ConfigureAwait(false);
        }

        // **In every project, not only the one selected**: the person is here in every project this terminal
        // shows, so an agent in any of them reads them as here. The selected one was taken just now with its registry.
        foreach (var project in projects.Where(p => Projects.Selected is not { } s || s.Name != p.Name))
        {
            await EnsureSeatAsync(project, null, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reads one project and draws its agents and conversations.</summary>
    /// <param name="project">The project to read.</param>
    /// <param name="cancellationToken">Stops the reads.</param>
    /// <returns>When both regions have been drawn.</returns>
    /// <remarks>
    /// The two reads are contained separately. A registry that answers and a conversation list
    /// that does not is a real state — the broker restarting between two calls — and a region
    /// that showed nothing because its neighbour failed would be hiding what it does know.
    /// </remarks>
    private async Task SelectAsync(ProjectSettings project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);

        var client = new BrokerClient(_directory.ClientFor(project));

        var registry = await BrokerDirectory.ReadAsync(async () =>
            await client.RegistryAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

        var listed = registry.Value is { } own
            ? await TurnsElsewhere.AddAsync(_directory, project, own, cancellationToken).ConfigureAwait(false)
            : null;

        // The broker narrows it, not this: what it left out is then counted for that agent too, over every page.
        var asked = (Only: ConversationsOf, Archived: _showArchived, AgentOnly: _showAgentOnly);
        var conversations = await BrokerDirectory.ReadAsync(async () =>
            await client.ConversationsAsync(
                asked.Only,
                includeArchived: asked.Archived,
                omitAgentOnly: !asked.AgentOnly,
                workingElsewhere: TurnsElsewhere.Names(registry.Value ?? [], listed ?? []),
                cancellationToken: cancellationToken)
                .ConfigureAwait(false))
            .ConfigureAwait(false);

        var holds = await RunnerReading.ReadAsync(_directory, cancellationToken, project.Name).ConfigureAwait(false);

        // Who merges this project's roadmap checks, marked on its row (SPEC.md §5.7); unread, nobody is marked.
        var coordinator = await BrokerDirectory.ReadAsync(async () =>
            await client.CoordinatorAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

        // **A read draws only the project still in view.** Enter and Escape start this off the work queue, so on a slow
        // broker it can return after the person has moved to another project, whose view would then list this one's
        // conversations and agents, and act on them under the other project's name.
        bool StillShown() => Current is { } shown && string.Equals(shown.Name.Value, project.Name.Value, StringComparison.Ordinal);

        // Unknown leaves what was shown only when it was this project's: arriving from another project with a read that
        // failed empties the panes, so one project's roadmaps are never listed, and acted on, in another's view.
        var arriving = !string.Equals(_panesFor, project.Name.Value, StringComparison.Ordinal);

        // What agents have proposed, with the rest of the project. Unknown leaves what was shown, rather than
        // emptying the pane because a broker did not answer.
        if (await Parley.Client.Roadmaps.WaitingProposals.ListAsync(client, cancellationToken).ConfigureAwait(false) is { } waiting)
        {
            if (StillShown())
            {
                ShowProposals(waiting);
            }
        }
        else if (arriving && StillShown())
        {
            ShowProposals([]);
            Proposals = null;
        }

        // The file problems waiting, with the proposals and by the same rule.
        await CountFileProblemsAsync(project, cancellationToken, arriving).ConfigureAwait(false);

        // The roadmaps already confirmed, listed above the conversations. Unknown leaves what was shown.
        if (await BrokerDirectory.ReadAsync(async () =>
                await client.RoadmapsAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false) is { Value: { } confirmed })
        {
            if (StillShown())
            {
                ShowPlans(confirmed);
            }
        }
        else if (arriving && StillShown())
        {
            ShowPlans([]);
        }

        if (StillShown())
        {
            _panesFor = project.Name.Value;
        }

        if (!StillShown())
        {
            return;
        }

        // Kept even when the read failed, so the count on screen is not quietly reset to zero by a
        // broker that stopped answering: a surface saying "nothing is left out" because it
        // could not ask is saying something it does not know. Set only for the project in view.
        // Nor is a list asked for before the filter or a switch was changed drawn over the one asked for since: whatever
        // changes one of them queues a read of its own.
        var listAsAsked = asked == (ConversationsOf, _showArchived, _showAgentOnly);

        if (listAsAsked && conversations.Value is { } page)
        {
            _omitted = page.Omitted;
        }

        Agents.Coordinator = coordinator.Value;
        _ = ShowHolds(holds);
        Agents.Show(listed, Catalogue(), registry.Problem, project.Name.Value);
        Show();

        if (listAsAsked)
        {
            Conversations.Show(
                Ordered(conversations.Value?.Items),
                conversations.Problem,
                _omitted,
                asked.Only,
                (KeyCommand.Label(ConversationsView.ShowAgentOnly, KeyCommand.Stroke(Registered, ShowAgentOnlyTitle)),
                    KeyCommand.Label(ConversationsView.ShowArchived, KeyCommand.Stroke(Registered, ShowArchivedTitle))));
        }

        // **A project read never clears a conversation that is open.** Enter and Escape start this read off the work
        // queue, so on a slow broker it can land after the person has opened a conversation; clearing then left the
        // transcript empty with the conversation on screen, and following stopped, since it follows what is open.
        if (_place.Viewing != Viewing.Conversation)
        {
            Transcript.Clear();
        }

        // The person's seat, from the registry just read. No name is asked for: the broker provides it.
        await EnsureSeatAsync(project, registry.Value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Puts a page of conversations in the order the person asked for.</summary>
    /// <param name="page">What the broker returned, or null when it could not be asked.</param>
    /// <returns>The conversations, ordered.</returns>
    /// <remarks>
    /// Sorted here rather than by the broker, because it is a preference about looking. Asking the
    /// broker to re-page in a different order every time somebody pressed a key would make a view
    /// preference cost a round trip and, worse, make two orderings two different pages.
    /// </remarks>
    private IReadOnlyList<ConversationSummary>? Ordered(IReadOnlyList<ConversationSummary>? page)
    {
        if (page is null)
        {
            return null;
        }

        var rows = ConversationsView.Sorted(ConversationsView.Rows(page), _sort);

        return [.. rows.Select(row => page.First(c => c.Id == row.Id))];
    }

    /// <summary>Changes how the conversations are ordered, and redraws.</summary>
    /// <returns>When the list has been redrawn.</returns>
    private Task SortConversations()
    {
        _sort = _sort == SortBy.Activity ? SortBy.Name : SortBy.Activity;
        Said = _sort == SortBy.Name ? "Sorted by name." : "Sorted by most recent activity.";

        Queue(token => Current is { } project ? SelectAsync(project, token) : Task.CompletedTask);

        return Task.CompletedTask;
    }

    /// <summary>Shows or hides the conversations between agents only, and redraws.</summary>
    /// <returns>When the list has been redrawn.</returns>
    private Task ToggleAgentOnly()
    {
        _showAgentOnly = !_showAgentOnly;
        Said = _showAgentOnly ? "Showing agent-to-agent conversations." : "Hiding agent-to-agent conversations.";

        Queue(token => Current is { } project ? SelectAsync(project, token) : Task.CompletedTask);

        return Task.CompletedTask;
    }

    /// <summary>Shows or hides the archived conversations, and redraws.</summary>
    /// <returns>When the list has been redrawn.</returns>
    private Task ToggleArchived()
    {
        _showArchived = !_showArchived;
        Said = _showArchived ? "Showing archived conversations." : "Hiding archived conversations.";

        Queue(token => Current is { } project ? SelectAsync(project, token) : Task.CompletedTask);

        return Task.CompletedTask;
    }

    /// <summary>The project the current view is about.</summary>
    /// <remarks>
    /// <b>The view's project, falling back to the list's selection.</b> They are the same until the
    /// projects list is off screen, which is exactly when every action inside a project runs -- so
    /// reading the list made those actions depend on a region nobody is looking at, and on a
    /// region that may never have been filled at all.
    /// </remarks>
    private ProjectSettings? Current =>
        _place.Project is { } named ? _directory.Find(named.Value) : Projects.Selected;

    /// <summary>What is said when filing a conversation away, or back, changed nothing.</summary>
    private const string NothingChanged = "Nothing changed.";

    /// <summary>Files the selected conversation away, or brings it back.</summary>
    /// <returns>When the change has been asked for.</returns>
    /// <remarks>
    /// <b>No typed name, by design.</b> Nothing is
    /// destroyed and one keystroke reverses it, so a door built for a purge would be a door in
    /// front of a light switch.
    /// </remarks>
    private Task ArchiveSelected()
    {
        if (Conversations.Selected is not { } conversation || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        var archived = conversation.Archived;

        Queue(async token =>
        {
            var client = new BrokerClient(_directory.ClientFor(project));

            var said = await BrokerDirectory.ReadAsync(async () =>
            {
                if (archived)
                {
                    return await client.UnarchiveAsync(conversation.Id, token).ConfigureAwait(false)
                        ? $"{conversation.Id} is back in the list."
                        : NothingChanged;
                }

                // Only what another project says is added here: the broker decides, from what it knows as it archives.
                var elsewhere = await TurnsElsewhere.NamesAsync(_directory, project, client.RegistryAsync, token).ConfigureAwait(false);
                var outcome = await client.ArchiveAsync(new ArchiveChoice([conversation.Id], WorkingElsewhere: elsewhere), token)
                    .ConfigureAwait(false);

                return outcome.Archived > 0 ? $"{conversation.Id} is archived."
                    : outcome.Left.Count > 0 ? ArchiveWords.Left(outcome.Left)[0]
                    : NothingChanged;
            }).ConfigureAwait(false);

            Said = Safe.Text(said.Value ?? said.Problem!);

            await SelectAsync(project, token).ConfigureAwait(false);
        });

        return Task.CompletedTask;
    }

    /// <summary>Opens the dialog that destroys the selected conversation.</summary>
    /// <returns>When the dialog is open.</returns>
    internal Task DestroyConversation() => DestroySelected();

    /// <summary>Opens the dialog that destroys the selected conversation.</summary>
    /// <returns>When the dialog is open.</returns>
    private Task DestroySelected()
    {
        if (App is not { } app
            || Conversations.Selected is not { } conversation
            || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        var row = ConversationsView.Rows([conversation])[0];
        var client = new BrokerClient(_directory.ClientFor(project));

        return Destroying.OpenAsync(app, client, row, Queue, async said =>
        {
            Said = said;

            await SelectAsync(project, _reading.Token).ConfigureAwait(false);
        });
    }

    /// <summary>What showing a project's health is called.</summary>
    private const string HealthTitle = "What needs you, and what the work came to";

    /// <summary>Shows the project's flags, waits, results, refusals and clarifications.</summary>
    /// <returns>When the reading has finished.</returns>
    /// <remarks>
    /// The project on screen, or the one under the cursor in the projects list, since this is offered from both.
    /// </remarks>
    private Task ShowHealth()
    {
        if (App is not { } app || (Current ?? Projects.Selected) is not { } project)
        {
            return Task.CompletedTask;
        }

        Queue(async cancellationToken =>
        {
            var client = new BrokerClient(_directory.ClientFor(project));

            var read = await BrokerDirectory.ReadAsync(async () => Health.Lines(
                await client.FlagsAsync(cancellationToken).ConfigureAwait(false),
                await client.WaitingAsync(cancellationToken).ConfigureAwait(false),
                await client.ResultsAsync(cancellationToken).ConfigureAwait(false),
                await client.RefusalsAsync(cancellationToken).ConfigureAwait(false),
                await client.MessageLengthsAsync(cancellationToken).ConfigureAwait(false),
                await client.ClarificationsAsync(cancellationToken).ConfigureAwait(false))).ConfigureAwait(false);

            if (!read.Reachable)
            {
                Said = read.Problem!;

                return;
            }

            _ = Health.Open(app, project.Name.Value, read.Value!);
        });

        return Settled;
    }

    /// <summary>Opens the dialogs that close the selected conversation now.</summary>
    /// <returns>When the first dialog is open.</returns>
    private Task CloseSelected()
    {
        if (App is not { } app
            || Conversations.Selected is not { } conversation
            || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        var row = ConversationsView.Rows([conversation])[0];
        var client = new BrokerClient(_directory.ClientFor(project));

        return Closing.OpenAsync(app, client, row, Queue, async said =>
        {
            Said = said;

            await SelectAsync(project, _reading.Token).ConfigureAwait(false);
        });
    }

    /// <summary>What the node last said about the turns and background work of the agent under the cursor, or null.</summary>
    internal TurnStanding? SelectedTurns =>
        Agents.Selected is { Seat: false } row && AgentName.TryCreate(row.Name, out var agent)
            ? Agents.Registry.FirstOrDefault(record => record.Name == agent)?.Turns
            : null;

    /// <summary>The background work list last opened, as drawn.</summary>
    internal BackgroundWorkView? BackgroundShown { get; private set; }

    /// <summary>The background work list's session, so it can be closed.</summary>
    internal SessionToken? BackgroundSession { get; private set; }

    /// <summary>Opens every background task of the agent under the cursor, by name (SPEC.md §11.6).</summary>
    /// <returns>Done: the list is read from the registry already held, so nothing is queued.</returns>
    /// <remarks>The row and its record are read once, so the title and the list are the same agent's whatever a refresh
    /// does meanwhile.</remarks>
    private Task BackgroundWorkOfSelected()
    {
        if (App is { } app
            && Agents.Selected is { Seat: false } row
            && AgentName.TryCreate(row.Name, out var agent)
            && Agents.Registry.FirstOrDefault(record => record.Name == agent)?.Turns is { BackgroundTasks: > 0 } turns)
        {
            (BackgroundShown, BackgroundSession) = BackgroundWorkView.Open(app, row.Name, turns);
        }

        return Task.CompletedTask;
    }

    /// <summary>Opens the page for what the agent under the cursor is responsible for.</summary>
    /// <returns>When the page has been queued.</returns>
    /// <remarks>
    /// Refuses the person's own seat: an ownership line is how peers choose which <em>agent</em> to send work to, and
    /// a person is not routed to by a roster entry. The record is the registry's as last read, so what the page says
    /// peers read is what this screen was last told and not a second read of its own.
    /// </remarks>
    private Task ResponsibilityOfSelected()
    {
        if (App is not { } app
            || Current is not { } project
            || Agents.Selected is not { Seat: false } row
            || !AgentName.TryCreate(row.Name, out var agent)
            || Agents.Registry.FirstOrDefault(record => record.Name == agent) is not { } record)
        {
            return Task.CompletedTask;
        }

        return Responsibility.OpenAsync(
            app,
            new BrokerClient(_directory.ClientFor(project)),
            record,
            Agents.Registry,
            project.Name.Value,
            RegistryFile,
            Queue,
            said =>
            {
                Said = said;

                return Task.CompletedTask;
            });
    }

    /// <summary>Asks every registered agent in this project what it owns.</summary>
    /// <returns>When the dialog is open.</returns>
    /// <remarks>
    /// <b>The seats are excluded, because a seat is a person.</b> An ownership line is how peers decide
    /// which agent to send work to, and somebody holding a seat is not routed to by a roster entry —
    /// asking them would spend a turn on a question that cannot apply. Retired agents go too: §10.2's
    /// retire stops them being routed to at all, so what they own is no longer a question anybody acts on.
    /// </remarks>
    /// <summary>The key that asks which of the person's questions are still open.</summary>
    internal const char StillOpenKey = 'o';

    /// <summary>What the command that asks which questions are still open is called.</summary>
    internal const string StillOpenTitle = "Ask which questions are still open";

    /// <summary>What this terminal last asked about which questions are still open, per project.</summary>
    private readonly StillOpenAsks _stillOpen = new();

    /// <summary>The list of agents asked, once it has been opened.</summary>
    internal StillOpenView? StillOpenShown { get; private set; }

    /// <summary>The list's session, so a test can close it as Escape does on a running loop.</summary>
    internal SessionToken? StillOpenSession { get; private set; }

    /// <summary>Asks each agent with questions waiting on the person in this project whether they are still open.</summary>
    /// <returns>When the round has been queued.</returns>
    /// <remarks>
    /// <para>
    /// <b>The console's round, run here</b> (<see cref="StillOpen.AskAsync"/>, owner 2026-11-06): one Request from the person
    /// to each agent in each conversation it has questions in, never twice to an agent still to reply, and the agent closes
    /// what was answered. Then the agents asked are listed with where each stands, read from their conversations; pressing
    /// it again reads them again.
    /// </para>
    /// <para>
    /// Needs the seat, because the Requests go out as the person.
    /// </para>
    /// </remarks>
    private Task AskWhichAreStillOpen()
    {
        if (App is not { } app || Current is not { } project || Voice() is not { } voice)
        {
            return Task.CompletedTask;
        }

        Queue(async token =>
        {
            var name = project.Name.Value;
            var read = await BrokerDirectory.ReadAsync(async () =>
                await StillOpen.AskAsync(
                        new BrokerClient(_directory.ClientFor(project)), voice, name, _stillOpen.Latest(), cancellationToken: token)
                    .ConfigureAwait(false))
                .ConfigureAwait(false);

            if (read.Value is not { } round)
            {
                Said = $"Could not ask which questions are still open: {read.Problem}";

                return;
            }

            _stillOpen.Replace([name], round.Asks);

            var standing = await StillOpen.StandingAsync(
                round.Asks,
                other => _directory.Find(other) is { } known ? new BrokerClient(_directory.ClientFor(known)) : null,
                token).ConfigureAwait(false);

            var says = StillOpen.Says(round);

            Said = says;

            // The round has gone out, so it is said; but its list is this project's, and opened over another project it
            // would read as that one's (review, lens 1 run C3 on ae1d0e0f).
            if (Current?.Name != project.Name)
            {
                return;
            }

            (StillOpenShown, StillOpenSession) = StillOpenView.Open(app, says, standing);
        });

        return Task.CompletedTask;
    }

    /// <summary>The Inbox command's key, with Alt.</summary>
    internal const char InboxKey = 'i';

    /// <summary>The Inbox command's name.</summary>
    internal const string InboxTitle = "Inbox: waiting on you, in flight and closed";

    /// <summary>The key that opens the exchanges a message names, with Alt.</summary>
    internal const char ReferenceKey = 'g';

    /// <summary>The name of that command when a message names several, or none.</summary>
    internal const string ReferenceTitle = "Open the exchanges this message names";

    /// <summary>The Inbox, once opened.</summary>
    internal InboxWindow? InboxShown { get; private set; }

    /// <summary>Its session, so a test can close it as a person would.</summary>
    internal SessionToken? InboxSession { get; private set; }

    /// <summary>The exchanges last opened from a message.</summary>
    internal ExchangeView? ExchangeShown { get; private set; }

    /// <summary>Its session.</summary>
    internal SessionToken? ExchangeSession { get; private set; }

    /// <summary>The references to exchanges in the message under the transcript's cursor.</summary>
    internal IReadOnlyList<ExchangeReference> ReferencesUnder =>
        Transcript.Under is { } message && Transcript.MessageText(message) is { } text
            ? ExchangeReferences.Find(text, _directory.NamesForOneMessage())
            : [];

    /// <summary>Each exchange that message names, once. One of the project in view names no project, however it was written.</summary>
    private List<(string? Project, long Exchange)> NamedUnder
    {
        get
        {
            // Asked once, not for each reference: it reads the projects' folder, and a message can name thousands.
            var own = Current?.Name.Value;

            return [.. ReferencesUnder.Select(found => (found.Project == own ? null : found.Project, found.Exchange)).Distinct()];
        }
    }

    /// <summary>What the reference command is called on the status line now: the exchange it opens, when there is one.</summary>
    internal string ReferenceSays =>
        NamedUnder is [var one]
            ? $"Open exchange {one.Project}#{one.Exchange.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
            : ReferenceTitle;

    /// <summary>Opens the Inbox for the project in view (spec 036).</summary>
    /// <returns>When the read has been queued.</returns>
    /// <remarks>
    /// The console's three views from the same derivation (<see cref="Inbox"/>) and the same window, read from this machine's
    /// settings. Needs no seat to read; a follow-up from it does, because it speaks as the person.
    /// </remarks>
    private Task OpenInbox()
    {
        if (App is not { } app || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        Queue(async token =>
        {
            // The Inbox's own project's seat, read when this runs: the project in view may have changed since the key.
            var me = Seats?.Held(project.Name.Value)?.Seat.Name ?? Seats?.Known(project.Name.Value)?.Name ?? PersonSeat.On(project.Name);
            var days = _directory.ManifestPath is { Length: > 0 } root
                ? Parley.Configuration.ParleySettings.ReadClosedDays(root)
                : Inbox.DefaultDays;

            var read = await BrokerDirectory.ReadAsync(async () =>
                await Inbox.ReadAsync(_directory, project, me, days, 0, DateTimeOffset.UtcNow, token)
                    .ConfigureAwait(false))
                .ConfigureAwait(false);

            if (read.Value is not { } reading)
            {
                Said = $"Could not read the Inbox: {read.Problem}";

                return;
            }

            // **A read can land after the person has moved on**: the Inbox opens only over the project it was read for.
            if (Current?.Name != project.Name)
            {
                return;
            }

            var (view, session) = InboxWindow.Open(app, project.Name.Value, reading);

            (InboxShown, InboxSession) = (view, session);

            view.Chosen += (_, row) =>
            {
                Prompting.Close(app, session);

                Queue(async _ =>
                {
                    // **Gone to, not only read.** Reading the row's conversation into the transcript left the place and
                    // the box on the conversation the person was in, so the next line went there, to an agent pulled into
                    // it; from the project view nothing was shown at all (review, lens 1 round 25).
                    if (Current?.Name != project.Name)
                    {
                        return;
                    }

                    await GoAsync(ViewPlace.Into(project.Name).Into(row.Conversation)).ConfigureAwait(false);

                    if (row.Last is { } last && Transcript.Reach(last.Id))
                    {
                        Focus(Panes.ToList().IndexOf(Transcript));
                    }
                });
            };

            view.FollowingUp += (_, row) => FollowUp(app, project, row);
            view.MarkingDone += (_, row) => MarkDone(app, project, row, session);
            view.ClosingTodo += (_, row) => CloseTodo(app, project, row, session);
        });

        return Task.CompletedTask;
    }

    /// <summary>Asks for a follow-up and sends it: a new Request to the row's agent in the row's conversation.</summary>
    /// <param name="app">The application.</param>
    /// <param name="project">The project.</param>
    /// <param name="row">The row.</param>
    /// <remarks>A person's line to an agent is a new Request (SPEC.md §5.6), so the row's own exchange is never reopened.</remarks>
    private void FollowUp(IApplication app, ProjectSettings project, InboxRow row)
    {
        // **The Inbox's own project, never whatever is in view when the key is pressed.** A conversation's name is unique
        // only within a project, so a follow-up sent through another project's broker landed in that project's
        // conversation of the same name, or started one.
        var voice = Seats?.Held(project.Name.Value) is { } inboxHeld
            ? new SeatVoice(_directory.AgentsFor(project), inboxHeld.Seat)
            : Current?.Name == project.Name ? Voice() : null;

        if (voice is null || !row.FollowUp)
        {
            Said = NoSeatToFollowUp;

            return;
        }

        var asking = Prompting.Text(
            InboxWindow.FollowUpTitle,
            $"A new request to {Safe.Text(row.Agent.Value)} in {Safe.Text(row.Conversation)}.");
        var asked = Prompting.Open(app, asking);

        asking.Done += (_, words) =>
        {
            Prompting.Close(app, asked);

            if (string.IsNullOrWhiteSpace(words))
            {
                Said = "Nothing was written, so nothing was sent.";

                return;
            }

            Queue(async token =>
            {
                var sent = await voice.RequestOpeningAsync(row.Agent, words, row.Conversation, token).ConfigureAwait(false);

                Said = sent.Says;
            });
        };
    }

    /// <summary>Said when a follow-up is asked for with no seat to send it from.</summary>
    private const string NoSeatToFollowUp = "A follow-up goes out as you, and you are not seated in this project.";

    /// <summary>The key that finds in all projects.</summary>
    internal static Key FindKey => Key.F9;

    /// <summary>The window that finds in all projects, once opened.</summary>
    internal FindWindow? FindShown { get; private set; }

    /// <summary>Its session, so a test can close it as a person would.</summary>
    internal SessionToken? FindSession { get; private set; }

    /// <summary>Opens <i>Find in all projects</i> (feature 084).</summary>
    /// <returns>When it is open.</returns>
    /// <remarks>Only operator reads: nothing the person looks for or finds is marked as read, and no search is recorded.</remarks>
    private Task OpenFind()
    {
        if (App is not { } app)
        {
            return Task.CompletedTask;
        }

        var (view, session) = FindWindow.Open(app);
        CancellationTokenSource? asking = null;

        (FindShown, FindSession) = (view, session);

        // A search still under way gives up when another begins or the window closes: it holds up the brokers it asks, and
        // every other read of this surface waits behind it.
        void Leave()
        {
            asking?.Cancel();
            Prompting.Close(app, session);
        }

        view.Closing += (_, _) => Leave();
        view.Chosen += (_, target) =>
        {
            Leave();
            GoTo(app, target);
        };
        view.Asking += (_, asked) =>
        {
            asking?.Cancel();

            var mine = asking = new CancellationTokenSource();

            Queue(async token =>
            {
                using var either = CancellationTokenSource.CreateLinkedTokenSource(token, mine.Token);

                try
                {
                    var query = FindQuery.Read(asked.Typed, _directory.NamesForOneMessage(), asWords: asked.AsWords);

                    await foreach (var result in FindReading.AskAsync(_directory, query, asked.Older, cancellationToken: either.Token).ConfigureAwait(false))
                    {
                        view.Show(asked, result);
                    }
                }
                catch (OperationCanceledException) when (mine.IsCancellationRequested)
                {
                    // The person looked for something else, or left.
                }
            });
        };

        return Task.CompletedTask;
    }

    /// <summary>Goes to what was found, in whichever project it is.</summary>
    /// <param name="app">The application.</param>
    /// <param name="target">Where to.</param>
    private void GoTo(IApplication app, FindTarget target)
    {
        if (_directory.Find(target.Project) is not { } project)
        {
            Said = $"This machine no longer has the project {target.Project}.";

            return;
        }

        void Go() => Queue(async _ =>
        {
            // Into the project first, so the panes beside the conversation are that project's, and Escape goes back to it.
            await GoAsync(ViewPlace.Into(project.Name)).ConfigureAwait(false);

            if (target.Conversation is { } conversation)
            {
                await GoAsync(ViewPlace.Into(project.Name).Into(conversation)).ConfigureAwait(false);

                if (target.Message > 0 && Transcript.Reach(target.Message))
                {
                    Focus(Panes.ToList().IndexOf(Transcript));
                }
            }
            else if (target.Agent is { } agent)
            {
                Agents.Pick(agent.Value);
                Focus(Panes.ToList().IndexOf(Agents));
            }
        });

        // A line being written is not thrown away unasked, unless it is for the conversation that is gone to.
        if (_place.Viewing == Viewing.Conversation
            && !(_place.Project == project.Name && _place.Title == target.Conversation)
            && !string.IsNullOrWhiteSpace(Line.Written))
        {
            var asked = Prompting.Choose(DiscardTitle, DiscardDescription, [KeepWriting, Discard]);
            var token = Prompting.Open(app, asked);

            asked.Done += (_, chosen) =>
            {
                Prompting.Close(app, token);

                if (chosen == Discard)
                {
                    Line.Written = string.Empty;
                    Go();
                }
            };

            return;
        }

        Go();
    }

    /// <summary>Opens the exchanges the message under the cursor names (spec 036, FR-025).</summary>
    /// <returns>When the read has been queued.</returns>
    private Task OpenReferences()
    {
        if (App is not { } app || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        var named = NamedUnder;

        if (named.Count == 0)
        {
            Said = "This message names no exchange.";

            return Task.CompletedTask;
        }

        Queue(async token =>
        {
            var details = new List<ExchangeDetail>();
            string? unread = null;

            // One project at a time, so one whose broker is stopped does not hide what the others hold.
            foreach (var within in named.GroupBy(one => one.Project))
            {
                if ((within.Key is null ? project : _directory.Find(within.Key)) is not { } home)
                {
                    unread = $"This machine no longer has the project {within.Key}.";

                    continue;
                }

                var read = await BrokerDirectory.ReadAsync(async () =>
                {
                    var broker = new BrokerClient(_directory.ClientFor(home));
                    var held = new List<ExchangeDetail>();

                    foreach (var (_, number) in within)
                    {
                        var conversation = await broker.LocateExchangeAsync(number, token).ConfigureAwait(false);

                        held.Add(await ExchangeDetail.ReadAsync(broker, number, conversation, token).ConfigureAwait(false)
                            with { Project = within.Key });
                    }

                    return held;
                }).ConfigureAwait(false);

                details.AddRange(read.Value ?? []);
                unread = read.Problem is { } problem ? $"Could not read the exchanges in {home.Name.Value}: {problem}" : unread;
            }

            if (unread is not null)
            {
                Said = unread;
            }

            if (details.Count == 0)
            {
                return;
            }

            // Exchange numbers are per project: opened over another project, alpha's exchange reads as that project's.
            if (Current?.Name != project.Name)
            {
                return;
            }

            (ExchangeShown, ExchangeSession) = ExchangeView.Open(app, details);
        });

        return Task.CompletedTask;
    }

    private Task AskEveryoneWhatTheyOwn()
    {
        if (App is not { } app || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        // Parley is excluded as well as the seats: it asks, it is never asked.
        var asking = Agents.Registry
            .Where(record => record.Status != AgentStatus.Retired)
            .Where(record => !string.Equals(record.Adapter, Seat.Adapter, StringComparison.Ordinal))
            .Where(record => !record.Facilitator)
            .Select(record => record.Name)
            .ToList();

        return Ownership.AskEveryAsync(
            app, new BrokerClient(_directory.ClientFor(project)), asking, Queue, said =>
            {
                Said = said;

                return Task.CompletedTask;
            });
    }

    /// <summary>Opens the ownership review for this project.</summary>
    /// <returns>When the review has been queued.</returns>
    /// <remarks>
    /// Handed the registry this surface last read, which is what the rows are built from; the question each agent is on
    /// is read afresh inside, because that is the half that moves while a person is looking.
    /// </remarks>
    private Task ReviewOwnership()
    {
        if (App is not { } app || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        return OwnershipReview.OpenAsync(
            app, new BrokerClient(_directory.ClientFor(project)), Agents.Registry, project.Name.Value, RegistryFile, Queue, said =>
            {
                Said = said;

                return Task.CompletedTask;
            });
    }

    /// <summary>Offers what an agent proposed in the open discussion for acceptance.</summary>
    /// <returns>When the discussion has been read and the dialog is open.</returns>
    /// <remarks>
    /// The roster is handed over as a lookup rather than a row, because which agent this is about is
    /// decided by the discussion and not by the cursor — so what the registry says about it cannot
    /// be gathered until afterwards.
    /// </remarks>
    private Task AcceptProposed()
    {
        if (App is not { } app
            || Current is not { } project
            || Transcript.Open is not { } conversation)
        {
            return Task.CompletedTask;
        }

        var client = new BrokerClient(_directory.ClientFor(project));

        return Ownership.ReviewAsync(
            app,
            client,
            conversation,
            Agents.Registry,
            RegistryFile,
            project.Name.Value,
            Queue,
            said =>
            {
                Said = said;

                return Task.CompletedTask;
            },
            _reading.Token);
    }

    /// <summary>Lists the selected project's files, and what can be done with each.</summary>
    /// <returns>When the list has been read and opened.</returns>
    private Task ShowFiles() => ShowFilesIn(null);

    /// <summary>Lists the selected conversation's files, and what can be done with each.</summary>
    /// <returns>When the list has been read and opened.</returns>
    private Task ShowConversationFiles() =>
        Conversations.Selected is { } chosen ? ShowFilesIn(chosen.Id) : Task.CompletedTask;

    /// <summary>Lists the selected conversation's images and other files, to open one.</summary>
    /// <returns>When the list has been read and opened.</returns>
    private Task ShowConversationMedia() =>
        Conversations.Selected is { } chosen ? ShowMediaIn(Current ?? Projects.Selected, chosen.Id) : Task.CompletedTask;

    /// <summary>Lists the open conversation's images and other files, to open one.</summary>
    /// <returns>When the list has been read and opened.</returns>
    private Task ShowOpenMedia() =>
        Transcript.Open is { } open ? ShowMediaIn(Current, open) : Task.CompletedTask;

    private Task ShowMediaIn(ProjectSettings? project, string conversation)
    {
        if (App is not { } app || project is null)
        {
            return Task.CompletedTask;
        }

        _ = Media.OpenAsync(
            app, new BrokerClient(_directory.ClientFor(project)), conversation, FileLauncher, Queue, said =>
            {
                Said = said;

                return Task.CompletedTask;
            },
            () => (Current ?? Projects.Selected)?.Name == project.Name);

        return Settled;
    }

    private Task ShowFilesIn(string? conversation)
    {
        if (App is not { } app || (Current ?? Projects.Selected) is not { } project)
        {
            return Task.CompletedTask;
        }

        _ = Files.OpenAsync(
            app, new BrokerClient(_directory.ClientFor(project)), project, conversation, FileLauncher, Queue, said =>
            {
                Said = said;

                return Task.CompletedTask;
            });

        return Settled;
    }

    /// <summary>Opens the Auto Accept switch for the project in view, and reads the settings again afterwards.</summary>
    /// <returns>When the read that opens the dialog has been queued.</returns>
    /// <remarks>
    /// Read again whatever was chosen, so the row always says what the broker holds rather than what this surface
    /// believes it asked for.
    /// </remarks>
    private Task AutoAccept()
    {
        if (App is not { } app || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        return AutoAccepting.OpenAsync(
            app, new BrokerClient(_directory.ClientFor(project)), project, Queue, async said =>
            {
                Said = said;

                if (_place.Viewing == Viewing.Configuration)
                {
                    await ReadConfigurationAsync(CancellationToken.None).ConfigureAwait(false);
                }
            });
    }

    private Task PruneSelected()
    {
        if (App is not { } app || (Current ?? Projects.Selected) is not { } project)
        {
            return Task.CompletedTask;
        }

        return Pruning.OpenAsync(
            app, new BrokerClient(_directory.ClientFor(project)), project, Queue, said =>
            {
                Said = said;

                return Task.CompletedTask;
            });
    }

    /// <summary>Sends a clarification on something this person holds, or answers a question waiting on them.</summary>
    /// <returns>When the dialog has been opened.</returns>
    /// <remarks>
    /// <para>
    /// Offered on anything owed — a Request, to ask its requester for what only it can give, or a Clarify, to
    /// answer it. The seat is asked for again at the send, for the reason <see cref="SendResult"/> gives.
    /// </para>
    /// <para>
    /// <b>Every question waiting on the person in the conversation on screen is offered, not only what this seat
    /// collected</b> (SPEC.md §5.6). A question the agent asked in an earlier session was collected then, so a list of
    /// what is held alone would say "nothing to clarify" beside a room that shows it waiting. The person chooses which
    /// question the words answer, and the reply goes on that question's exchange.
    /// </para>
    /// </remarks>
    internal Task Clarify()
    {
        if (App is not { } app || Held is not { } hold || Voice() is null || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        var waiting = Room.Snapshot;

        if (!OfferedHere(waiting, project, hold))
        {
            Said = RoomFromElsewhere;

            return Task.CompletedTask;
        }

        var choices = hold.Delivered
            .Where(one => one.Owes)
            .Select(one => (Label: Participation.Label(one), Exchange: one.Message.ExchangeId, Shown: Participation.Asked(one)))
            .ToList();

        foreach (var item in waiting.Items)
        {
            foreach (var question in item.Questions.Where(q => choices.All(c => c.Exchange != q.Exchange)))
            {
                choices.Add(RoomLine(item.Peer, question));
            }
        }

        if (choices.Count == 0)
        {
            Said = "Nothing is waiting on you to clarify.";

            return Task.CompletedTask;
        }

        choices = Numbered(choices);

        var choosing = Prompting.Choose(Participation.ClarifyTitle, "Which one?", [.. choices.Select(c => c.Label)]);
        var picking = Prompting.Open(app, choosing);

        choosing.Done += (_, picked) =>
        {
            Prompting.Close(app, picking);

            var chosen = choices.Find(c => c.Label == picked);

            if (chosen.Label is null)
            {
                Said = picked is null ? string.Empty : "That is no longer one you hold.";

                return;
            }

            var form = new FormDialog(
                Participation.ClarifyTitle + Environment.NewLine + chosen.Shown,
                [new FormField("What do you need from them, or what did they ask for?", string.Empty, Participation.RequiredProblem, Long: true)]);

            var writing = Prompting.Open(app, form);

            form.Done += (_, values) =>
            {
                Prompting.Close(app, writing);

                if (values is null)
                {
                    Said = string.Empty;

                    return;
                }

                var text = values[0];

                Queue(async cancellationToken =>
                {
                    // The project the question was chosen in, never whatever is in view when this runs: an exchange's
                    // number means something else in another project (lens 2).
                    if (VoiceIn(project) is not { } seat)
                    {
                        Said = Participation.Gone;

                        return;
                    }

                    var sent = await seat.Speaking
                        .ClarifyAsync(seat.Holding, chosen.Exchange, text, cancellationToken)
                        .ConfigureAwait(false);

                    Said = sent.Says;

                    await SelectAsync(project, cancellationToken).ConfigureAwait(false);
                });
            };
        };

        return Task.CompletedTask;
    }

    /// <summary>What the key that goes to the next message waiting on the person is called.</summary>
    internal const string NextWaitingTitle = "Go to the next message waiting on you";

    /// <summary>Moves the cursor to the next message waiting on the person, oldest first and round again.</summary>
    /// <returns>A completed task; nothing here reads the broker.</returns>
    /// <remarks>
    /// So the person stays in the conversation and reads each with what is around it. From what the room already holds,
    /// which comes from the broker, so it covers what an earlier session collected.
    /// </remarks>
    internal Task NextWaiting()
    {
        var waiting = Room.Outstanding
            .SelectMany(item => item.Questions)
            .Where(question => question.At is not null)
            .OrderBy(question => question.At)
            .ToList();

        if (waiting.Count == 0)
        {
            Said = "Nothing here is waiting on you.";

            return Task.CompletedTask;
        }

        var next = waiting.Find(question => question.At > _lastWaitingReached) ?? waiting[0];

        _lastWaitingReached = next.At!.Value;

        if (Transcript.Reach(_lastWaitingReached))
        {
            Focus(Panes.ToList().IndexOf(Transcript));
        }
        else
        {
            Said = RoomRegion.Unreachable;
        }

        return Task.CompletedTask;
    }

    /// <summary>Starts a new conversation from the message under the cursor, with it quoted in the box.</summary>
    /// <returns>When the dialog has been opened.</returns>
    /// <remarks>
    /// Read from the broker's record of that message, and only its author is ticked. A cursor on no message starts one
    /// with an empty box. Nothing exists until the person sends: the link is recorded by <see cref="SendLine"/>.
    /// </remarks>
    internal Task SpinOff()
    {
        if (App is not { } app || Current is not { } project || Transcript.Open is not { } parent)
        {
            return Task.CompletedTask;
        }

        var under = Transcript.Under;
        var client = new BrokerClient(_directory.ClientFor(project));

        var form = new FormDialog(
            SpinningOff.Title,
            [
                new FormField(
                    SpinningOff.Door + " Conversation name — " + ConversationName.Rule,
                    Participation.Suggested(),
                    Participation.ConversationProblem,
                    Correct: ConversationName.Correct,
                    Corrected: ConversationName.WasCorrected),
            ]);

        var token = Prompting.Open(app, form);

        form.Done += (_, values) =>
        {
            Prompting.Close(app, token);

            if (values is null)
            {
                Said = string.Empty;

                return;
            }

            var name = values[0].Trim();

            Queue(async reading =>
            {
                // Told now rather than after the person has written everything: the box would then belong to a
                // conversation that already exists, and their words would go into it.
                var there = await client.ExportAsync(name, reading).ConfigureAwait(false);

                if (SpinningOff.NameProblem(name, parent, there) is { } problem)
                {
                    Said = $"Nothing was started: {problem}";

                    return;
                }

                var export = await client.ExportAsync(parent, reading).ConfigureAwait(false);

                // A spin-off of something itself not yet sent has no parent to name.
                if (export.Exchanges.Count == 0 && (export.Moves is not { Count: > 0 }))
                {
                    Said = "Nothing was started: this conversation has nothing in it yet, so send it first.";

                    return;
                }

                var message = under is { } id ? export.Messages.FirstOrDefault(m => m.Id == id) : null;

                // A line of the person's own first, with the quote below it where they can read it before they send it.
                var quote = message is null ? string.Empty : "\n" + Parley.Client.Rendering.Quoting.Of(message, parent).TrimEnd();

                _pending = (project.Name.Value, name, message is null || PersonSeat.Is(message.From) ? [] : [message.From]);
                _spinningOff = (project.Name.Value, name, parent);

                await GoAsync(ViewPlace.Into(project.Name).Into(name)).ConfigureAwait(false);

                // Words, never a command: a command begins with a slash, and a quote begins with a line break and a name.
                Line.Rewrite(now => string.IsNullOrWhiteSpace(now) ? quote : now);

                Line.ShowFromTheTop();

                Focus(Panes.ToList().IndexOf(Line));
            });
        };

        return Task.CompletedTask;
    }

    /// <summary>Goes to a conversation this one is linked to, or that entries moved to or from.</summary>
    /// <returns>When the work to open the choice has been queued.</returns>
    internal Task GoToRelated()
    {
        if (App is not { } app || Current is not { } project || Transcript.Open is not { } here)
        {
            return Task.CompletedTask;
        }

        var client = new BrokerClient(_directory.ClientFor(project));

        Queue(async token =>
        {
            var export = await client.ExportAsync(here, token).ConfigureAwait(false);

            IReadOnlyList<string> related =
            [
                .. new[] { export.Links?.Parent }.OfType<string>()
                    .Concat(export.Links?.Children ?? [])
                    .Concat((export.Moves ?? []).Select(move => Parley.Client.Rendering.ConversationWording.OtherSide(move, here)))
                    .Distinct(StringComparer.Ordinal),
            ];

            if (related.Count == 0)
            {
                Said = NoRelated;

                return;
            }

            var rows = related.Select(id => (Id: id, Row: Safe.Text(id))).ToList();
            var choosing = Prompting.Choose(RelatedTitle, "Which conversation?", [.. rows.Select(r => r.Row)]);
            var opened = Prompting.Open(app, choosing);

            choosing.Done += (_, picked) =>
            {
                Prompting.Close(app, opened);

                if (rows.FirstOrDefault(r => r.Row == picked).Id is { } id)
                {
                    Queue(_ => GoAsync(ViewPlace.Into(project.Name).Into(id)));
                }
            };
        });

        return Task.CompletedTask;
    }

    /// <summary>Moves entries of the conversation on screen to another, starting from the one under the cursor.</summary>
    /// <returns>When the work to open the dialog has been queued.</returns>
    internal Task MoveEntries()
    {
        if (App is not { } app || Current is not { } project || Transcript.Open is not { } source)
        {
            return Task.CompletedTask;
        }

        var under = Transcript.Under;
        var client = new BrokerClient(_directory.ClientFor(project));

        Queue(async token =>
        {
            var export = await client.ExportAsync(source, token).ConfigureAwait(false);
            var exchange = under is { } id ? export.Messages.FirstOrDefault(m => m.Id == id)?.ExchangeId : null;

            await Moving.OpenAsync(app, client, source, exchange, Queue, async (said, destination) =>
            {
                Said = said;

                if (destination is not null)
                {
                    await GoAsync(ViewPlace.Into(project.Name).Into(destination)).ConfigureAwait(false);
                }
            }, token).ConfigureAwait(false);
        });

        return Task.CompletedTask;
    }

    /// <summary>What waits on the person in one project, read from that project's broker now.</summary>
    /// <param name="project">The project.</param>
    /// <param name="me">The person's seat there.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The read, or why it could not be made.</returns>
    /// <remarks>Here because only the shell builds an operator client: a partial elsewhere asks for this read instead.</remarks>
    private Task<ProjectRead<IReadOnlyList<Delivered>>> OwedNowAsync(
        ProjectSettings project, AgentName me, CancellationToken cancellationToken) =>
        BrokerDirectory.ReadAsync(async () =>
            await WaitingOnThePerson.ReadAsync(new BrokerClient(_directory.ClientFor(project)), me, cancellationToken)
                .ConfigureAwait(false));

    /// <summary>Closes a Request waiting on the person, without answering it.</summary>
    /// <returns>When the dialog has been opened.</returns>
    /// <remarks>
    /// The list <see cref="Clarify"/> offers, for the same reason (what is waiting on the person is more than what this seat
    /// collected), less the to-dos: closing the last one is the person's yes to a waiting poll (SPEC.md §5.0), which this
    /// dialog does not say, and they have their own Close that does (exchange #251). The list leaves out the to-dos it can
    /// see; what it cannot (mail collected says nothing of it, the room is this conversation's, and one the person asked
    /// back on waits on nobody's list of theirs) is refused just before the close by a fresh read of the exchange's own group.
    /// </remarks>
    internal Task CloseRequest()
    {
        if (App is not { } app || Held is not { } hold || Current is not { } project)
        {
            return Task.CompletedTask;
        }

        // The room's list is drawn from a read that can land after the person moved on, and closing from it closed another
        // project's exchange of the same number (lens 2): act on it only when it, and the seat whose mail is offered, are
        // this project's (lens 1 on #136 closed beta's exchange from alpha's mail).
        var waiting = Room.Snapshot;

        if (!OfferedHere(waiting, project, hold))
        {
            Said = RoomFromElsewhere;

            return Task.CompletedTask;
        }

        var todos = waiting.Items.SelectMany(item => item.Questions).Where(q => q.TodoFrom is not null).Select(q => q.Exchange).ToHashSet();
        var choices = hold.Delivered
            .Where(one => one.Owes && !todos.Contains(one.Message.ExchangeId))
            .Select(one => (Label: Participation.Label(one), Exchange: one.Message.ExchangeId, Shown: string.Empty))
            .ToList();

        foreach (var item in waiting.Items)
        {
            foreach (var question in item.Questions.Where(q => q.TodoFrom is null && choices.All(c => c.Exchange != q.Exchange)))
            {
                choices.Add(RoomLine(item.Peer, question));
            }
        }

        if (choices.Count == 0)
        {
            Said = TodosWaiting.Count > 0
                ? $"Nothing but to-dos is waiting on you. {_commands.Label(CloseTodoTitle)} closes one."
                : "Nothing is waiting on you to close.";

            return Task.CompletedTask;
        }

        var lines = WithSteps(Numbered(choices), waiting, EndingSteps, HeldStepWords.CloseInAList)
            .Select(one => (one.Label, one.Exchange, one.OfSteps))
            .ToList();

        return ClosingARequest.OpenAsync(app, new BrokerClient(_directory.ClientFor(project)), hold, lines, Queue,
            (exchange, token) => RefusalToCloseWithoutAnswerAsync(project, exchange, token), async said =>
        {
            Said = said;

            await SelectAsync(project, _reading.Token).ConfigureAwait(false);
        });
    }

    /// <summary>Why the person's close without answering must not close an exchange, read from the exchange itself.</summary>
    /// <param name="project">The project it is in.</param>
    /// <param name="exchange">The exchange chosen.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The sentence the person is told, or null to close it.</returns>
    /// <remarks>
    /// Any to-do, whoever owes its next move (<see cref="TodoLookup"/>): one the person asked back on is not waiting on them,
    /// and its close still votes. A read that failed closes nothing rather than guessing, as Close and Mark done do.
    /// </remarks>
    private async Task<string?> RefusalToCloseWithoutAnswerAsync(ProjectSettings project, long exchange, CancellationToken cancellationToken)
    {
        var todo = await BrokerDirectory.ReadAsync(async () =>
            await TodoLookup.IsTodoAsync(new BrokerClient(_directory.ClientFor(project)), exchange, cancellationToken)
                .ConfigureAwait(false)).ConfigureAwait(false);

        if (todo.Problem is { } problem)
        {
            return $"Nothing was closed. {problem}";
        }

        return todo.Value switch
        {
            null => "Nothing was closed: it moved to another conversation as it was read. Look again and choose.",
            true => $"That is a to-do, so nothing was closed. Open its conversation or the Inbox and use {_commands.Label(CloseTodoTitle)} "
                + "there, which says what it does, while it waits on you; if you asked back on it, the agent answers first.",
            false => null,
        };
    }

    /// <summary>Closes one to-do without an answer, after reading again that it is still one waiting on the person.</summary>
    /// <param name="project">The project it is in.</param>
    /// <param name="exchange">The to-do's exchange.</param>
    /// <param name="cancellationToken">Cancels the close.</param>
    /// <returns>What happened, in a sentence.</returns>
    /// <remarks>
    /// Here, beside <see cref="CloseRequest"/>, because only the shell builds an operator client. The broker's <c>close_request</c> would close any open Request the person is party to, so the same fresh check Mark
    /// done makes comes first: a stale list or a number that means something else by now closes nothing.
    /// </remarks>
    private async Task<string> CloseTodoAsync(ProjectSettings project, long exchange, CancellationToken cancellationToken)
    {
        if (Seats?.Held(project.Name.Value) is not { } projectHeld)
        {
            return "Closing it acts as you, and you are not seated in this project.";
        }

        var owed = await OwedNowAsync(project, projectHeld.Seat.Name, cancellationToken).ConfigureAwait(false);

        if (RefusalToCloseTodo(owed, exchange) is { } refused)
        {
            return refused;
        }

        return await ClosingARequest
            .CloseTodoAsync(new BrokerClient(_directory.ClientFor(project)), projectHeld, exchange, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Reads one conversation and draws it.</summary>
    /// <param name="project">The project it belongs to.</param>
    /// <param name="conversationId">Which conversation.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>When the transcript region has been drawn.</returns>
    internal async Task OpenAsync(
        ProjectSettings project,
        string conversationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);

        var read = await BrokerDirectory.ReadAsync(
            () => ReadWithFilesAsync(new BrokerClient(_directory.ClientFor(project)), conversationId, cancellationToken))
            .ConfigureAwait(false);

        Transcript.Show(conversationId, project.Name.Value, read.Value.Export, read.Problem, read.Value.Files);

        await FillRoomAsync(project, conversationId, read.Value.Export, cancellationToken).ConfigureAwait(false);

        // Followed only once it has been read. A conversation that could not be read already says why,
        // and asking a broker that did not answer every few seconds would say it again each time.
        if (read.Problem is null)
        {
            StartFollowing(project, conversationId);
        }
    }

    /// <summary>Reads a conversation and the files placed in it, which its transcript draws where they were placed.</summary>
    /// <param name="client">The operator's client.</param>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="cancellationToken">Stops the reads.</param>
    /// <returns>The conversation and its files.</returns>
    /// <remarks>
    /// <b>The files are read apart from the conversation.</b> A file list the broker cannot answer, because the file
    /// location or a row in it is broken, leaves the transcript without its placement lines rather than leaving the
    /// person without the conversation. Media (<c>Alt+e</c>) reads the list again and says what went wrong there.
    /// </remarks>
    private static async Task<(ConversationExport Export, IReadOnlyList<SharedFile> Files)> ReadWithFilesAsync(
        BrokerClient client, string conversationId, CancellationToken cancellationToken)
    {
        var export = await client.ExportAsync(conversationId, cancellationToken).ConfigureAwait(false);

        if (export.Destroyed is not null)
        {
            return (export, []);
        }

        try
        {
            return (export, await Placements.EveryAsync(client, conversationId, cancellationToken).ConfigureAwait(false));
        }
        catch (Grpc.Core.RpcException) when (!cancellationToken.IsCancellationRequested)
        {
            return (export, []);
        }
    }

    /// <summary>Fills the room's column from the conversation and the broker's wait-for graph.</summary>
    /// <param name="project">The project.</param>
    /// <param name="conversationId">Which conversation, so a draft is never carried into another one.</param>
    /// <param name="export">The conversation, or null when it could not be read.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>When the column has been drawn.</returns>
    /// <remarks>
    /// <para>
    /// <b>The wait-for graph is the second read, and it is what makes one input line possible.</b> An exchange
    /// snapshot carries no parties, so whose move it is comes from the broker's own graph rather than from
    /// reconstructing turn logic here.
    /// </para>
    /// <para>
    /// A graph that could not be read leaves the participants listed and nothing owed, rather than an empty
    /// column: who is in a conversation is known from the export alone, and losing that as well would report
    /// less than was actually read.
    /// </para>
    /// </remarks>
    private async Task FillRoomAsync(
        ProjectSettings project,
        string conversationId,
        ConversationExport? export,
        CancellationToken cancellationToken)
    {
        // The agents this machine can start that have not registered: named in the room, since an agent just added is not in
        // the registry until it has run once, and leaving it out would say it does not exist.
        Room.Unstarted = UnstartedIn(null);

        if (export is null)
        {
            // The draft goes with the room: one left from the conversation before would address this one's line to
            // that conversation's recipients, in whichever project it was.
            Drafting = null;
            HeldHere = [];
            Room.Show([], [], Held is not null);

            return;
        }

        if (Held is not { } hold)
        {
            // No seat, so there is no "you" for anything to be owed by. The participants are still worth
            // showing, and the column says a seat is wanted. **So is everyone else in the project**: what the
            // room lists does not depend on whether a seat is held, only whether anybody can be ticked.
            var unseatedRegistry = await BrokerDirectory.ReadAsync(async () =>
                await new BrokerClient(_directory.ClientFor(project))
                    .RegistryAsync(cancellationToken).ConfigureAwait(false))
                .ConfigureAwait(false);

            var unseatedRows = unseatedRegistry.Value is { } unseated
                ? await TurnsElsewhere.AddAsync(_directory, project, unseated, cancellationToken).ConfigureAwait(false)
                : null;

            var participants = Pairing.Participants(export).OrderBy(a => a.Value, StringComparer.Ordinal).ToList();

            var unseatedActivity = Activities.Of(export, [], unseatedRows);

            Room.Unstarted = UnstartedIn(unseatedRegistry.Value);
            SayAtWork(project, conversationId, export, [], unseatedActivity, unseatedRows);

            Room.Show(
                [.. participants.Select(a => new PairState(a, null, Turn.Nobody))],
                [],
                seated: false,
                me: null,
                addressed: null,
                activity: unseatedActivity,
                now: null,
                others: RoomRoster.NotInIt(unseatedRegistry.Value, participants, me: null));

            return;
        }

        var waiting = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(_directory.ClientFor(project))
                .WaitingAsync(cancellationToken).ConfigureAwait(false))
            .ConfigureAwait(false);

        // **Who is running, for the marks beside each name.** A registry that could not be read leaves the
        // marks blank rather than guessing, which `Activities` says and `RoomRegion.Glyph` draws.
        var registry = await BrokerDirectory.ReadAsync(async () =>
            await new BrokerClient(_directory.ClientFor(project))
                .RegistryAsync(cancellationToken).ConfigureAwait(false))
            .ConfigureAwait(false);

        // A turn another project asked for is reported there alone, so the others are asked before an agent is drawn idle.
        var rows = registry.Value is { } rolled
            ? await TurnsElsewhere.AddAsync(_directory, project, rolled, cancellationToken).ConfigureAwait(false)
            : null;

        var activity = Activities.Of(export, waiting.Value ?? [], rows);

        SayAtWork(project, conversationId, export, waiting.Value ?? [], activity, rows);
        await SayNotSetUpAsync(project, export, waiting.Value ?? [], hold.Seat.Name, registry.Value, cancellationToken).ConfigureAwait(false);

        Room.Unstarted = UnstartedIn(registry.Value);

        var pairs = Pairing.From(export, waiting.Value ?? [], hold.Seat.Name);

        // A conversation named and not yet spoken in has nobody in it as far as the broker knows; the agents it was
        // started for are its participants until the first message makes that true.
        if (_pending is { } pending && pending.Project == project.Name.Value
            && pending.Conversation == conversationId && export.Messages.Count == 0)
        {
            pairs =
            [
                .. pairs,
                .. pending.Peers
                    .Where(peer => pairs.All(pair => pair.Peer != peer))
                    .Select(peer => new PairState(peer, null, Turn.Nobody)),
            ];
        }

        // Rebuilt from the pair state that was just read, keeping what the person had already decided about it: the
        // chips a completion wrote and who the line is addressed to — **for this conversation only** (`_drafted`).
        var here = (project.Name.Value, conversationId);
        var was = _drafted == here ? Drafting : null;

        // Parley is never a recipient: it receives nobody's work, and a line addressed to it would be refused by the
        // broker (SPEC.md §10.1). It stays in the room column, named, because it is in the conversation.
        Drafting = new Draft([.. pairs.Where(pair => !Facilitation.Is(pair.Peer))]) { Text = Line.WrittenOnTheLoop() };
        _drafted = here;
        _draftedWith = hold;

        if (was is null && Addressing.Recall(here.Item1, here.Item2) is { } remembered)
        {
            // **What the person chose last time they were here, restarts included** (`AddressBook`). Only agents still in
            // the conversation: addressing one that is not would open a request and pull it in, which is a different act
            // from the one that was remembered. Nobody left means everyone, which is where a conversation starts.
            var still = remembered.Where(agent => Drafting.Pairs.Any(pair => pair.Peer == agent)).ToList();

            if (still.Count > 0)
            {
                Drafting.AddressTo(still);
            }
        }

        if (was is not null)
        {
            // **The chips, or the words stop being words.** `Text` is carried above, so a name a
            // completion wrote is still in the box — while the record that it was *addressing* lived only on
            // the draft being replaced. Losing it means `Says` has nothing to take back out, and the next
            // Enter puts `@name` into a payload: the one thing §13's envelope exists to have ignored, with
            // nothing on screen saying so.
            foreach (var chip in was.Chips)
            {
                Drafting.Chip(chip);
            }

            // **And the addressing, which is the person's own decision and not the deployment's.** A draft
            // narrowed to one agent would otherwise widen itself back to the room while somebody was still
            // typing to them.
            if (was.Narrowed)
            {
                Drafting.AddressTo([.. was.Recipients]);
            }
            else
            {
                foreach (var added in was.Recipients.Except(pairs.Select(pair => pair.Peer)))
                {
                    Drafting.Widen(added);
                }
            }
        }

        // **The column is drawn after the draft, because its ticks are the draft's recipients.** Drawing it
        // first would show the set from the previous read until the next one finished, which is the whole of
        // what a checklist must never do.
        Room.Show(
            pairs,
            Outstanding(export, waiting.Value ?? [], hold.Seat.Name),
            seated: true,
            hold.Seat.Name,
            Drafting.Recipients,
            activity,
            now: null,
            others: RoomRoster.NotInIt(registry.Value, pairs.Select(pair => pair.Peer), hold.Seat.Name),
            project: project.Name.Value,
            conversation: conversationId);
        Line.Show(Drafting, seated: true, Near());
    }

    /// <summary>The agents this machine can start that have not registered, by role.</summary>
    /// <param name="registry">The registry as just read, or null to go by what the agents pane last held.</param>
    /// <returns>The roles the room names as never run.</returns>
    /// <remarks>
    /// <b>Checked against the registry read for the room, not the agents pane's older read</b>, so an agent
    /// started from the room is not listed twice, once registered and once as never run. The pane
    /// is read when the project is, and a start from the room does not read the project again.
    /// </remarks>
    private IReadOnlyList<string> UnstartedIn(IReadOnlyList<AgentRecord>? registry) =>
    [
        .. Agents.Rows
            .Where(row => row.State == AgentsRegion.CataloguedOnly)
            .Select(row => row.Name)
            .Where(role => registry is null
                           || !registry.Any(a => a.Name.Role == role
                                                 && string.Equals(a.Name.Machine, NodeCatalogue.Machine, StringComparison.Ordinal))),
    ];

    /// <summary>What is waiting on this person in the conversation on screen, one item per agent.</summary>
    /// <param name="export">The conversation as it was read.</param>
    /// <param name="waiting">The wait-for graph.</param>
    /// <param name="me">The person.</param>
    /// <returns>One item per agent with questions waiting on the person.</returns>
    /// <remarks>
    /// <see cref="WaitingOnYou"/>, which the web page reads too. It lists every exchange waiting, not
    /// one per agent, so a person with five of an agent's questions waiting is shown five.
    /// </remarks>
    private static IReadOnlyList<OutstandingItem> Outstanding(
        ConversationExport export,
        IReadOnlyList<WaitingEdge> waiting,
        AgentName me) =>
        [.. WaitingOnYou.From(export, waiting, me).Select(on => new OutstandingItem(on.Peer, on.Questions))];

    /// <summary>Lists one agent's questions waiting on this person, and shows the one chosen where it was asked.</summary>
    /// <param name="item">The agent and its questions.</param>
    /// <remarks>
    /// <para>
    /// The agent once with a count, Enter for the list, and choosing one moves the transcript to that question so
    /// it is read in its context rather than hunted for.
    /// </para>
    /// <para>
    /// Each entry is numbered, which keeps two questions that start with the same words apart, and says when it was asked.
    /// A question the agent settled while the list was open is no longer in the transcript's record of what is owed, and
    /// says so rather than moving the reader.
    /// </para>
    /// </remarks>
    private void ListQuestions(OutstandingItem item)
    {
        if (App is not { } app)
        {
            return;
        }

        // A to-do is marked in the list, in the Inbox's word (spec 045, FR-007).
        var entries = item.Questions
            .Select((question, at) => (
                Question: question,
                Label: $"{at + 1}. {LocalTime.MinuteColumn(question.AskedUtc)}  {Safe.Text(Cut(question.Asked))}"
                    + (question.TodoFrom is null ? string.Empty : $" ({ResultTodos.Tag})")
                    + Followed(question)))
            .ToList();

        var dialog = Prompting.Choose(
            RoomRegion.ListTitle(item.Peer.Value), RoomRegion.ListSays, [.. entries.Select(e => e.Label)]);
        var token = Prompting.Open(app, dialog);

        dialog.Done += (_, chosen) =>
        {
            Prompting.Close(app, token);

            if (entries.FirstOrDefault(e => string.Equals(e.Label, chosen, StringComparison.Ordinal)) is not
                { Question: { } question })
            {
                return;
            }

            // Still waiting? The room is redrawn on every follow, so a settled question is gone from it by now.
            if (Room.Waiting(item.Peer) is { } now && now.All(q => q.Exchange != question.Exchange))
            {
                Said = RoomRegion.SettledSince;

                return;
            }

            if (question.At is { } at && Transcript.Reach(at))
            {
                Focus(Panes.ToList().IndexOf(Transcript));
            }
            else
            {
                Said = RoomRegion.Unreachable;
            }
        };
    }

    /// <summary>The start of a question, short enough for one row of the list.</summary>
    /// <param name="said">The words.</param>
    /// <returns>Up to seventy characters on one line, with an ellipsis when cut.</returns>
    private static string Cut(string said)
    {
        var flat = string.Join(' ', said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        if (flat.Length <= 70)
        {
            return flat;
        }

        var at = char.IsHighSurrogate(flat[68]) ? 68 : 69;

        return string.Concat(flat.AsSpan(0, at), "\u2026");
    }

    /// <summary>
    /// Reads this machine's catalogue, which is the one fact about a deployment the broker never
    /// sees.
    /// </summary>
    /// <returns>What this machine could start, or an empty catalogue.</returns>
    /// <remarks>
    /// <para>
    /// Read fresh on every draw rather than held. Somebody may edit it by hand while this is open,
    /// and an agents region showing a catalogue from a minute ago would report an agent that is no
    /// longer startable as though it were.
    /// </para>
    /// <para>
    /// <b>One file per machine</b>, shared by every project and the same one the write goes to, because one
    /// checkout may answer in several projects.
    /// </para>
    /// </remarks>
    private NodeCatalogue Catalogue() =>
        RegistryFile is { } file && NodeCatalogue.TryReadFrom(file, out var catalogue, out _)
            ? catalogue
            : NodeCatalogue.Empty;

    /// <summary>This machine's Agents registry, where an accepted ownership line is written (SPEC.md §4.1.2).</summary>
    /// <remarks>
    /// The file <see cref="Catalogue"/> reads, resolved the same way, so a line is written where this machine's node and
    /// adapters read it and never into a file only this surface looks at. Null with no root and nothing named, so a
    /// write is refused rather than made beside the working directory.
    /// </remarks>
    private string? RegistryFile => new Catalogue(ManifestPath, CataloguePath).Proposed();

    /// <summary>Asks every project's broker what it speaks and what it holds, all at once.</summary>
    /// <param name="projects">The projects to ask.</param>
    /// <param name="cancellationToken">Stops the reads.</param>
    /// <returns>What each said, and what is in each that answered, by project name.</returns>
    /// <remarks>
    /// The counts are asked only of a broker that answered in this build's protocol. One that did not
    /// could not answer the next two questions either, and asking would add two more timeouts to every
    /// refresh of a deployment that already has something wrong with it. A count that could not be read
    /// is left out rather than shown as zero.
    /// </remarks>
    private async Task<(IReadOnlyDictionary<string, ProjectHealth> Health, IReadOnlyDictionary<string, ProjectFigures> Figures)>
        SurveyAsync(IReadOnlyList<ProjectSettings> projects, CancellationToken cancellationToken)
    {
        var asked = projects.Select(async project =>
        {
            var client = new BrokerClient(_directory.ClientFor(project));

            var read = await BrokerDirectory.ReadAsync(async () =>
                await client.ImplementsAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

            var health = new ProjectHealth(
                read.Value?.Protocol, read.Problem, read.Value?.BrokerVersion, read.Value?.StoreProblems);

            if (!health.Agrees)
            {
                return (project.Name.Value, Health: health, Figures: (ProjectFigures?)null);
            }

            var registry = await BrokerDirectory.ReadAsync(async () =>
                await client.RegistryAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

            var conversations = await BrokerDirectory.ReadAsync(async () =>
                await client.ConversationsAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
                .ConfigureAwait(false);

            // What agents have put forward for the person to decide, counted with the rest. Null when the broker
            // cannot say, which a row leaves out rather than showing as none.
            var counted = await BrokerDirectory.ReadAsync(async () =>
                await client.ProposalCountAsync(ProposalState.Waiting, cancellationToken).ConfigureAwait(false))
                .ConfigureAwait(false);
            int? proposals = counted.Reachable ? counted.Value : null;

            // The file problems waiting, by the same rule: null when the broker cannot say.
            var problems = await Parley.Client.Files.FileProblemSaid.WaitingAsync(client, cancellationToken).ConfigureAwait(false);

            var figures = registry.Value is { } agents && conversations.Value is { } page
                ? ProjectFigures.Of(agents, page, proposals, problems)
                : null;

            return (project.Name.Value, Health: health, Figures: figures);
        });

        var answers = await Task.WhenAll(asked).ConfigureAwait(false);

        // **A deployment whose parts are not from one release is said on the message line, once**: the version
        // numbers do not say a store's shape, so nothing else would tell the person. Said again only
        // when the words change, because this runs on every refresh.
        var warned = answers
            .SelectMany(a => a.Health.Warnings(BuildIdentity.Version).Select(w => $"{a.Value}: {w}"))
            .ToList();

        var warning = string.Join(" ", warned);

        if (warning.Length > 0 && !string.Equals(warning, _lastWarning, StringComparison.Ordinal))
        {
            Said = Safe.Text(warning);
        }

        _lastWarning = warning;

        return (
            answers.ToDictionary(a => a.Value, a => a.Health, StringComparer.Ordinal),
            answers
                .Where(a => a.Figures is not null)
                .ToDictionary(a => a.Value, a => a.Figures!, StringComparer.Ordinal));
    }

    /// <summary>Collects one outcome and one text, then sends them as the Result.</summary>
    /// <param name="app">The application the dialogs open in.</param>
    /// <param name="project">The project the Request was chosen in, which the Result goes to whatever is in view by then.</param>
    /// <param name="asked">What was asked, already made safe to draw, shown above the form.</param>
    /// <param name="exchange">The exchange it belongs to.</param>
    /// <param name="ofSteps">What the outcome does to steps held under it, or nothing.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>When the Result has been sent, or abandoned.</returns>
    /// <remarks>
    /// The outcome is chosen from <c>SeatVoice.Outcomes</c>, so <c>closed</c> can never appear among them.
    /// </remarks>
    private Task ResolveAsync(
        IApplication app,
        ProjectSettings project,
        string asked,
        long exchange,
        string ofSteps,
        CancellationToken cancellationToken)
    {
        // A Request is answered whole: one outcome and one text (SPEC.md §5.3).
        const string id = PayloadShape.WholeRequest;

        List<FormField> fields =
        [
            // With what the outcome does to steps held under it, where it is chosen (SPEC.md §5.3).
            new($"{Participation.OutcomeLabel(id)} {ofSteps}".TrimEnd(), SeatVoice.Outcomes[0].Value, Outcome),
            new(Participation.SaidLabel(id), string.Empty, Participation.ResultProblem),
        ];

        var form = new FormDialog(
            Participation.ResultTitle + Environment.NewLine + asked,
            fields);

        var token = Prompting.Open(app, form);

        form.Done += (_, values) =>
        {
            Prompting.Close(app, token);

            if (values is null)
            {
                return;
            }

            IReadOnlyList<(string Id, string Text, string Outcome)> resolutions = [(id, values[1], values[0].Trim())];

            Queue(async token2 =>
            {
                // **Asked for again here too.** The outer dialog picks a question and this one takes the words, so
                // the seat can go while somebody writes the answer. The rule is "at the send" rather than
                // "at the composer".
                if (VoiceIn(project) is not { } seat)
                {
                    Said = Participation.Gone;

                    return;
                }

                // Through the overload that settles the seat as well, so this surface never strikes
                // a Request off its own list while the broker still believes it open.
                var answered = await seat.Speaking
                    .ResultAsync(seat.Holding, exchange, resolutions, token2)
                    .ConfigureAwait(false);

                Said = answered.Says;

                await SelectAsync(project, token2).ConfigureAwait(false);
            });
        };

        return Task.CompletedTask;

        static string? Outcome(string typed) =>
            SeatVoice.Outcomes.Any(o => string.Equals(o.Value, typed.Trim(), StringComparison.Ordinal))
                ? null
                : $"One of: {string.Join(", ", SeatVoice.Outcomes.Select(o => o.Value))}";
    }

    /// <summary>Opens the form that sends a participant a Request.</summary>
    /// <param name="inConversation">
    /// The conversation to continue, or null to suggest a new one. **This is the whole difference between
    /// starting and continuing.**
    /// </param>
    /// <param name="to">
    /// The agent the Request is for, when the person already chose it on its row, or null to ask. Asking again for
    /// an agent somebody has just picked is the picker contradicting the row.
    /// </param>
    /// <returns>When the dialog has been opened.</returns>
    /// <remarks>
    /// <para>
    /// One composer, because there is one way to say something to an agent and it is answered (principle
    /// 2.7). An announcement is a Request asking for an acknowledgement.
    /// </para>
    /// <para>
    /// The fields are collected in the order §5.1 puts them — why, then what, then what counts as finished.
    /// </para>
    /// </remarks>
    private Task Compose(string? inConversation, AgentName? to = null)
    {
        if (App is not { } app || Voice() is null || (Current ?? Projects.Selected) is not { } project)
        {
            return Task.CompletedTask;
        }

        // **Already chosen, from the row it was started on**: Enter on an agent's row offers to
        // start a conversation with that agent, and asking which peer again would be asking a question just answered.
        if (to is { } chosenAlready)
        {
            Open(chosenAlready, null);

            return Task.CompletedTask;
        }

        // **The peer is chosen from the roster rather than typed.** A row is spelled by whichever source
        // knows it; choosing carries the identity, and the label only has to read well.
        //
        // Everything the project has, minus this person's own seat: nobody asks themselves, and an
        // agent that has never run is a legitimate thing to ask — §12.3 routes spawn-on-demand
        // through the catalogue, which is exactly what a never-run-but-startable row is.
        var peers = Peers();

        if (peers.Count == 0)
        {
            Said = Participation.NoPeers;

            return Task.CompletedTask;
        }

        // Its own title, not the composer's: `ActionShapeTests` requires every dialog to answer to a distinct one.
        // **Everybody at once, on both paths.** §7.1's cap is per peer, so N questions to N different peers
        // hold one slot each and saturate nothing. The row is first in the list because it is what somebody
        // scrolling a long roster came for.
        var everybody = EveryAgent();

        var rows = everybody.Count == 0
            ? peers
            : (IReadOnlyList<string>)[Participation.Everyone(everybody.Count), .. peers];

        var picking = Prompting.Choose(
            Participation.WhichPeer,
            inConversation is null ? Participation.StartTitle : Participation.RequestTitle,
            rows);

        var pick = Prompting.Open(app, picking);

        picking.Done += (_, chosen) =>
        {
            Prompting.Close(app, pick);

            if (chosen is null)
            {
                return;
            }

            if (Participation.IsEveryone(chosen, everybody.Count))
            {
                Open(null, everybody);

                return;
            }

            if (Resolve(chosen, out var peer))
            {
                Open(peer, null);
            }
        };

        return Task.CompletedTask;

        void Open(AgentName? peer, IReadOnlyList<AgentName>? all)
        {
        // **Starting a conversation asks for its name and nothing else**, then takes the person into the
        // transcript with the box focused, so what they say is written where it will be read.
        if (inConversation is null)
        {
            NameThenSpeak([.. all ?? (peer is { } one ? [one] : [])], project);

            return;
        }

        // **Everything that is prose is a long field, and the name is not.** A request's text may run to the
        // whole of rule 8.4's cap. A conversation name stays one line: it is a token that has to survive being
        // written down and read back, and Enter in it is how every form on this surface is finished.
        //
        // **The name field applies its own rule as it is typed**, so a refusal never arrives with the form
        // closed and the words gone.
        //
        // **Two fields**: §5.1 is the ask and its conversation; a receiver that cannot scope it sends a Clarify.
        // The ask keeps a second line saying what a good one contains.
        var fields = new List<FormField>
        {
            new(
                $"{Framing.Ask}. {Framing.AskWhy}",
                string.Empty,
                Participation.RequiredProblem,
                Long: true),
            new(
                "Conversation name — " + ConversationName.Rule,
                inConversation,
                Participation.ConversationProblem,
                Correct: ConversationName.Correct,
                Corrected: ConversationName.WasCorrected),
        };

        var form = new FormDialog(Participation.RequestTitle, fields);
        var token = Prompting.Open(app, form);

        form.Done += (_, values) =>
        {
            Prompting.Close(app, token);

            if (values is null)
            {
                Said = string.Empty;

                return;
            }

            // **The seat is asked for again here, and the one captured when the form opened is
            // thrown away.** A composer is open for as long as somebody takes to write, and the
            // idle sweep runs on every draw, so the seat can go while they are still typing. A
            // captured voice would go on speaking under a name the book had already released, which is
            // a transcript row attributed to somebody who had left.
            Queue(async cancellationToken =>
            {
                // In the project the form was opened in: the conversation it names is that project's (lens 2).
                if (VoiceIn(project) is not { } seat)
                {
                    Said = Participation.Gone;

                    return;
                }

                var (speaking, holding) = seat;

                Said = (all, peer) switch
                {
                    // The hold goes in rather than only the voice, because sending to everybody is
                    // one send per recipient with the idle sweep running throughout: it re-reads the
                    // seat before each one and stops rather than finishing under a released name.
                    ({ } everybody, _) => await speaking.RequestEveryoneAsync(
                        holding, everybody, values[0], values[1], cancellationToken).ConfigureAwait(false),

                    (_, { } one) => await speaking.RequestAsync(one, values[0], values[1], cancellationToken)
                        .ConfigureAwait(false),

                    _ => Participation.Gone,
                };

                await SelectAsync(project, cancellationToken).ConfigureAwait(false);
            });
        };
        }
    }

    /// <summary>A conversation the person has named and not yet spoken in, and who it is for.</summary>
    /// <remarks>
    /// <b>A conversation exists when its first message does</b> (SPEC.md §5.0), so naming one creates nothing at the
    /// broker. The surface remembers the name and the agents it was started for until the first send makes it real, and
    /// the room shows them as its participants meanwhile. Once the conversation has any message the record is ignored.
    /// </remarks>
    private (string Project, string Conversation, IReadOnlyList<AgentName> Peers)? _pending;

    /// <summary>The action's name, and the dialog's.</summary>
    internal const string RelatedTitle = "Go to a related conversation";

    /// <summary>What is said when a Request is asked for in a spin-off not yet sent.</summary>
    internal const string SpinOffGoesFromTheBox = "This conversation starts with what is in the box. Press Enter there to send it.";

    /// <summary>What is said when there is nowhere to go.</summary>
    internal const string NoRelated = "No other conversation is linked to this one.";

    // A spin-off not yet sent: the link is recorded when its first words are, and not before (SPEC.md §5.0).
    private (string Project, string Conversation, string Parent)? _spinningOff;

    /// <summary>Asks for a conversation's name, then opens it empty with the box focused.</summary>
    /// <param name="peers">Who it is for.</param>
    /// <param name="project">The project it is in.</param>
    private void NameThenSpeak(IReadOnlyList<AgentName> peers, ProjectSettings project)
    {
        if (App is not { } app)
        {
            return;
        }

        var form = new FormDialog(
            Participation.NameTitle,
            [
                new FormField(
                    "Conversation name — " + ConversationName.Rule,
                    Participation.Suggested(),
                    Participation.ConversationProblem,
                    Correct: ConversationName.Correct,
                    Corrected: ConversationName.WasCorrected),
            ]);

        var token = Prompting.Open(app, form);

        form.Done += (_, values) =>
        {
            Prompting.Close(app, token);

            if (values is null)
            {
                Said = string.Empty;

                return;
            }

            var name = values[0].Trim();

            Queue(async _ =>
            {
                _pending = (project.Name.Value, name, peers);

                await GoAsync(ViewPlace.Into(project.Name).Into(name)).ConfigureAwait(false);

                // The box, not the transcript: they named it in order to say something in it.
                Focus(Panes.ToList().IndexOf(Line));
            });
        };
    }

    /// <summary>Everyone in this project a person could speak to.</summary>
    /// <returns>Their rows' names, in the order the roster shows them.</returns>
    /// <remarks>
    /// The person is left out because nobody asks themselves — recognised by role, since the person seat is the one
    /// row a surface speaks as, whichever machine this terminal is on. Every other row is offered,
    /// including one that has never run — §12.3 routes spawn-on-demand through the catalogue, so a
    /// never-run-but-startable row is a legitimate thing to ask, and leaving it out would hide the
    /// agents a person most needs to wake.
    /// </remarks>
    private IReadOnlyList<string> Peers() =>
    [
        .. Agents.Standings
            .Where(row => !(AgentName.TryCreate(row.Name, out var name) && PersonSeat.Is(name)))
            .Select(row => row.Name)
            .OrderBy(name => name, StringComparer.Ordinal),
    ];

    /// <summary>Every agent in this project a broadcast reaches.</summary>
    /// <returns>The agents, in the order the roster shows them.</returns>
    /// <remarks>
    /// <para>
    /// <b>Agents, not people.</b> Every seat is left out — this person's and everybody else's. A
    /// seat is somebody at a desk rather than something that can be started, and "tell all the
    /// agents" addressed to a colleague is a different act from the one somebody chose.
    /// </para>
    /// <para>
    /// <b>A retired agent is not addressed rather than addressed and refused.</b> §14 refuses a
    /// Request to one, so including them would manufacture a refusal per retired row and
    /// report it beside the real ones — a broadcast that says "3 refused" about agents somebody
    /// deliberately retired reads as a fault.
    /// </para>
    /// <para>
    /// A row the roster shows and this cannot resolve is dropped rather than guessed at. Both
    /// spellings resolve (see <see cref="Resolve"/>), so what reaches here is a roster fault, and
    /// silently addressing the wrong agent is worse than telling one fewer.
    /// </para>
    /// </remarks>
    private IReadOnlyList<AgentName> EveryAgent() =>
    [
        .. Agents.Standings
            .Where(row => !row.Seat && !row.Retired)
            .OrderBy(row => row.Name, StringComparer.Ordinal)
            .Select(row => Resolve(row.Name, out var peer) ? (AgentName?)peer : null)
            .OfType<AgentName>(),
    ];

    /// <summary>Turns a row's name back into the agent it names.</summary>
    /// <param name="chosen">The row's name, as the roster spelled it.</param>
    /// <param name="peer">The agent.</param>
    /// <returns>Whether it named one.</returns>
    /// <remarks>
    /// A registration is spelled <c>role@machine</c> and a catalogue key is a role, so a row carries
    /// whichever its source knew. Both are accepted here, which is the one place that has to know —
    /// and because the value came from a list rather than from a person, a row this cannot resolve
    /// is a fault in the roster rather than a typing mistake.
    /// </remarks>
    private static bool Resolve(string chosen, out AgentName peer) =>
        AgentName.TryCreate(chosen, out peer) || MachineName.TryNameHere(chosen, out peer);

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        // **Guarded, because being disposed twice is the ordinary case rather than the odd one.**
        // The application disposes the view it was running when its session ends, and the caller
        // holds it in a `using` as well — so an unguarded Cancel on an already-disposed source
        // throws while somebody is quitting, which is the least recoverable moment there is.
        if (disposing && !_closed)
        {
            _closed = true;

            _touching?.Dispose();
            _touching = null;

            // Cancelled before the base disposes the views, so a read still in flight cannot draw
            // into a region that has gone. The seat book's streams are not this object's to end;
            // TerminalCommand owns those and ends them when the process does.
            _reading.Cancel();
            _reading.Dispose();

            // Already cancelled with the token it is linked to; released here so it is not left for
            // the finaliser.
            lock (_followGate)
            {
                _following?.Dispose();
                _following = null;
            }
        }

        base.Dispose(disposing);
    }

    /// <summary>A region's title, which is also what the status line calls it.</summary>
    /// <param name="region">The region.</param>
    /// <returns>Its title.</returns>
    private static string NameOf(View region) => region.Title;

    /// <summary>The manifest to write into, saying so when there is none.</summary>
    /// <returns>The path, or null when this surface was given its projects.</returns>
    private string? Manifest()
    {
        if (ManifestPath is { Length: > 0 } path)
        {
            return path;
        }

        Said = "This surface was given its projects, so there is nowhere to write one.";

        return null;
    }

    /// <summary>Takes what a screen said and shows it, then reads the project again.</summary>
    /// <param name="project">The project to read again.</param>
    /// <returns>What to hand a screen that reports when it is done.</returns>
    /// <remarks>
    /// The re-read is the point: an agent that has just been retired must not still be drawn as
    /// running, and the row is a rendering of the registry rather than a copy of it.
    /// </remarks>
    private Func<string, Task> Reported(ProjectSettings project) =>
        async said =>
        {
            Said = said;

            await SelectAsync(project, _reading.Token).ConfigureAwait(false);
        };

    /// <summary>Takes what a screen said and shows it, then reads the projects again.</summary>
    /// <param name="said">What the command wrote.</param>
    /// <returns>When the projects have been read again.</returns>
    private async Task Reporting(string said)
    {
        Said = said;

        await RefreshAsync(_reading.Token).ConfigureAwait(false);
    }

    /// <summary>Runs a read after whatever is already running, and remembers it.</summary>
    /// <param name="read">The read to run.</param>
    /// <remarks>
    /// <para>
    /// Chained rather than run at once, and that is the fix rather than the tidy version. Two
    /// reads racing means the slower one draws last: hold an arrow key down the projects list and
    /// the agents region ends up showing whichever project's broker happened to answer last, which
    /// is not the one the highlight is on. Ordering them means the last key pressed is the last
    /// thing drawn.
    /// </para>
    /// <para>
    /// A read that faults is swallowed here on purpose. Every broker read is already contained by
    /// <see cref="BrokerDirectory.ReadAsync{T}"/>, so what could reach this is a defect rather
    /// than an unreachable broker — and taking the surface down over one region's redraw is the
    /// failure a person can do least about.
    /// </para>
    /// <para>
    /// <b>Extending the chain is one step, under a lock, and reading it is the same step.</b>
    /// Reading the field, chaining off it and writing it back is three, and two callers arriving
    /// together both chain off the same link: the work still runs, so nothing is lost and a count
    /// taken afterwards proves nothing, but it runs <i>beside</i> the work that displaced it rather
    /// than after it, and <see cref="Settled"/> stops covering it. That is both halves of what this
    /// exists for gone at once — the ordering a person sees, and the determinism every driven test
    /// in this suite rests on. Measured rather than reasoned about: sixty-four callers at once
    /// overlapped twenty-three times and left forty-five outside the task handed back.
    /// </para>
    /// </remarks>
    private void Queue(Func<CancellationToken, Task> read)
    {
        lock (_chain)
        {
            _work = Chain(read);
        }
    }

    /// <summary>The next link, built from the chain the caller already holds the lock on.</summary>
    private Task Chain(Func<CancellationToken, Task> read) =>
        _work.ContinueWith(
            async _ =>
            {
                try
                {
                    await read(_reading.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The surface is going away. Not news, and saying so would put "the operation
                    // was cancelled" on screen every time somebody quit.
                }
                catch (Exception failure)
                {
                    // **Everything, and it is said rather than swallowed**: an unobserved fault would make the
                    // next `await Settled` rethrow somebody else's exception long after its cause.
                    //
                    // Every broker read is already contained by BrokerDirectory.ReadAsync, so what
                    // reaches here is a defect — and the right answer to a defect in one region's
                    // redraw is a sentence on the status line, not the end of a session that is
                    // showing three other projects.
                    Said = failure.Message;
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default).Unwrap();

    /// <summary>Queues work that throws, so a test can prove the containment above.</summary>
    /// <param name="failure">What to throw.</param>
    /// <remarks>
    /// Internal and test-only, and deliberately not a flag on a real read: the property being
    /// checked is what the queue does with an exception, and reaching it through a broker that
    /// happened to misbehave would test the broker instead.
    /// </remarks>
    internal void Failing(Exception failure) => Queue(_ => Task.FromException(failure));

    /// <summary>Queues arbitrary work, so a test can prove the ordering above.</summary>
    /// <param name="work">What to run.</param>
    /// <remarks>
    /// Internal and test-only, for the reason <see cref="Failing"/> is: the property is what the
    /// queue does with several pieces of work, and reaching it through brokers that happened to
    /// answer at different speeds would be testing the brokers.
    /// </remarks>
    internal void Queued(Func<CancellationToken, Task> work) => Queue(work);
}

/// <summary>One thing the focused region can do, and the letter that does it.</summary>
/// <param name="Key">The letter that, with Alt, takes the action.</param>
/// <param name="Label">What it is called, in the same words the dialog uses.</param>
/// <param name="Run">Doing it.</param>
/// <param name="Chord">
/// The keystroke that takes it where Alt and a letter do not, or <see langword="null"/> for an ordinary letter.
/// </param>
/// <param name="Costs">
/// What taking it costs whoever it reaches, or null when it costs nobody anything.
/// </param>
/// <param name="Category">
/// What this action is about, or <see langword="null"/> when nobody has said. Null rather than a
/// default, because filing an action under a category somebody did not choose would be the surface
/// inventing a fact — the bar shows an unclassified action under <c>Other</c>, visibly, and a test
/// fails the build when anything lands there.
/// </param>
/// <param name="Group">
/// The run of related actions this belongs to, or <see langword="null"/> for none. A record rather than
/// a name so that a run's position is a property of the run: see <see cref="ActionGroup"/>.
/// </param>
/// <param name="Order">Where it sits inside its run.</param>
/// <remarks>
/// <para>
/// A record rather than a method per action so that the status line and the key handler read the
/// same list. Two copies of "what can be done here" is how a surface comes to offer something no
/// key takes, or take something nothing offered.
/// </para>
/// <para>
/// <b><see cref="Costs"/> is shown in the menu and never on the status line</b>, and the split is
/// what makes it affordable. Two clauses on the status line is fifty columns that push every
/// action behind <c>?</c> at any ordinary width. A menu is a list somebody reads; a status line is a
/// reminder of what they already know.
/// </para>
/// <para>
/// <b><see cref="Chord"/> is for an action whose key is not Alt and a letter</b> (Enter, Space, a function
/// key). Where it is set it is both what dispatches the action and how the action is written, and
/// <see cref="Key"/> is unused. A chord action is still an action: it has a label, so it reaches the
/// status line and the menu, and `EveryKeyIsOfferedTests` holds this surface to naming every key a
/// person could press.
/// </para>
/// </remarks>
internal sealed record RegionAction(
    char Key,
    string Label,
    Func<Task> Run,
    string? Costs = null,
    Key? Chord = null,
    ActionCategory? Category = null,
    ActionGroup? Group = null,
    int Order = 0)
{
    /// <summary>How this action's key is written, wherever it is offered.</summary>
    /// <remarks>Alt and the letter; <see cref="Shell.Typed"/> says why.</remarks>
    public string Stroke => Chord?.ToString() ?? Shell.Alt(Key);

    /// <summary>The run this action falls in, named or not.</summary>
    /// <remarks>
    /// Defaulted here rather than at every call site, so a caller states a group only when it has one
    /// to state. <see cref="ActionGroup.Ungrouped"/> sorts last for the reason given on it.
    /// </remarks>
    public ActionGroup Grouping => Group ?? ActionGroup.Ungrouped;

    /// <summary>Whether a keystroke takes this action.</summary>
    /// <param name="key">What arrived.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool Answers(Key key) => Chord is { } chord
        ? key == chord
        : Shell.Typed(key, Key);
}
