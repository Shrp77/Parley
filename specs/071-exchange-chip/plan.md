# Plan 071: a message's number and state at a glance

Spec: [spec.md](spec.md). Mockups: `artifacts/mockups/361-meta-line/a/` (git-ignored; Option A, chosen on exchange #361).
Built on `main` after feature 070 merges, because both change the conversation page.

## Where it lives

Only `src/Parley.Web`: `Pages/Conversations/_Conversation.cshtml` (each turn's header and meta line),
`Detail.cshtml.cs` (the chip's words), `Detail.cshtml` (the page script: move picking, thread focus, the follow redraw),
`Brand/components.css`. No protocol, broker, terminal or export change (spec: out of scope).

## The header

Each turn's `p.attribution` becomes a header row with two sides:

- **Left:** the sender's short name in bold; under it "to you" / a short name / "to N agents" (on a phone only, when more than
  one) and the time. On a wide page the names, the chips and the time are one row, the time after the chips. The full names
  move into the info panel. A short name is the role, except that an agent whose role reads as the person's (`you` in any
  letter case) or Parley's, or whose role another participant of the conversation shares, is named by its full address.
- **Right:** one chip per exchange of the turn, `#N · <state>` with the state's icon, then the info button.

The chip's words come from a new `DetailModel.ChipOf(Message)`, returning a small record (exchange number, a `ChipKind`, the
word, the icon path), read from the exchange's record as `StateOf` is today, never from the words (FR-010):

| The record | Word | Icon |
|---|---|---|
| open | Open | clock (schedule) |
| finished done / answered / acknowledged | Done | check in a circle |
| finished blocked | Blocked | block |
| closed with outcome `closed`, by the person or by the agents' consensus (SPEC.md §5.0) | Closed | minus in a circle |
| settled by another exchange's Result | Settled in #M | arrow |
| a to-do's ending | its ending: Done, Closed, Answered, Acknowledged or Settled in #M (a to-do closed with its conversation says Closed) | the chip's own icon for that ending: Done for Done, Answered and Acknowledged; Closed; Settled; Blocked (the to-do mark under the entry keeps `TodoIcons.For(kind)`, so the two can differ) |
| not in the export | no chip, `#N` only | none |

Colour, from the console's tokens only, adds to the word and icon (FR-002). The chip says Closed and not who closed it,
because the same outcome is written when the person closes an exchange and when the agents close the conversation by
consensus; the panel's full state says what the record says.

## The info panel: `<details>`

The info button is the `<summary>` of a `<details class="msg-info">` placed right after the header row, so it works with no
script, is one tab stop, and opens with Enter or Space (FR-007). The summary is drawn at the header's right edge (it
is placed against `.msg-top`, which is `position: relative`; the summary sits in the header row's reserved space) and the panel's body opens under the header,
above the words, as in the mockup (a3, a5). The summary's accessible name is "Details of #N" (or "Details of exchanges #N,
#M"), and the chips carry their state in text, so a screen reader hears sender, time, each exchange and its state, and
that details can be shown.

Inside, a definition list and the buttons, which are everything today's `p.meta` line says (FR-003, SC-002):

- Type; From and To in full (`Speaker.From`/`To` with the machine); Written by (`ResponderModel`).
- Exchange: `StateOf` in full; for a send to several, each exchange and its state.
- How a to-do ended (today's `p.todo-state` title text; where it came from stays beneath the Request as `Reading.TodoLine`); history reads on a Request (`ReadsOf`, SPEC §5.8;
  the owner chose to keep them in the full header in exchange #366, and §5.8 says so).
- Sent: the full date and time (`LocalTime`).
- Spin off (link), Thread (N) (the existing `.thread-focus` button, unchanged class and data so the script keeps working),
  Move (opens picking with this entry ticked, the same as the page's Move command then a tick).

`p.meta` is removed. `p.todo-state` (the To do mark) and the reply line with Waiting on you's buttons stay where they are and
always visible (FR-006).

## Move picking

`.move-pick` moves from the meta line into the header, beside the chips, shown only while picking (FR-005). Opening picking
closes every open `msg-info`.

## The follow redraw

The transcript region is replaced when its digest changes. An open `<details>` would close on every redraw, so the page
script records which turns have their panel open (by turn id) before the swap and reopens them after, as it already keeps a
thread focus. The `open` attribute is not part of the digest.

## Phone

On a phone the header row, the summary and the panel's buttons are at least 48 px tall (FR-008). No name is cut short,
since a full address is shown exactly where the role alone would mislead. Each name is one unit (`span.nm`, the first
holding its "to"), drawn whole on a line: one that does not fit the room left on a line, beside the info button or after
another name, moves down a line rather than breaking inside a word. Only a name wider than its line wraps, after "to", after
its `@` (a `<wbr>`), a hyphen or a space, and inside a word only where one part is itself wider than its line. On a card
under 15rem the names flow around the floated info button, and under 7rem they start below it, so their line is the whole card. On a wider card, a phone's included, the
header keeps the button's 2.75rem column on every line. So a part that fits the card but not the card less that column
breaks inside a word: a 31-letter role with no hyphen at 360 and 412, or at 448 and 600 with larger text, and a long
machine name with no hyphen. This is a known low, kept. "to 2 agents" is held whole by no-break spaces. Nothing lowers the
narrowest a name may be drawn, so it is never squeezed to a letter a line.

Find searches each part of a header the reader reads as one whole: the sender, the "to" list and each chip, across their
`<wbr>`, spans and bold number. It reads a no-break space as a space, and skips a header's text this width does not draw
("to 2 agents" on a wide page, the names it stands for on a phone), searching again when the phone's width is crossed.

The layout on a phone:

- The names are drawn whole beside the chips or not beside them at all: when they do not fit side by side, the chips move
  under the names, at the right. The names never shrink to make room for a chip.
- The chips' column takes all the room the names leave. A chip whose word grows on a live update (Open can become Done,
  Blocked, Closed or Settled in #N, and an open to-do also Answered or Acknowledged) grows into that room, and the header
  keeps its height while the longer word fits there; when it no longer fits, the chips move one row down. Nothing wider is
  reserved, because at 360 and 412 with normal text the mockups' layout (a1, a3) leaves no room beside "orders" or
  "billing-and-invoicing" for any word wider than Open.
- A card too narrow for both (a reply's card on a small phone, or larger text; a container query on the header) draws
  the names around the info button and the chips as a column on a row of their own; narrower still, the names start under
  the button.
- Where the panel's values would have under 8rem beside their labels, each label sits above its value.

On a wide page the names, the chips and the time share a row that wraps the same way: the "to" list grows only to its own
width and gives way first, the chips take the rest of the row, and the chips and the time move under the names together.
The list is never wider than the row, so a long address wraps and the page never scrolls sideways.

Checked with the phone audit at 360, 412 and 448, normal and 130% (SC-003), and against 070's dock and sheets.

## Text safety

Names, addresses and the model are Razor-encoded text, as today (FR-009). The chip's state is from the record. Nothing in a
message's words reaches the header or the panel.

## Tests (watched failing first)

In `tests/Parley.Web.Tests`, a new `ExchangeChipTests` over the transcript console fixtures:

- each state of the table above gives its word, icon and chip; a send to several gives one chip per exchange;
- no `p.meta` remains, and every fact it held is in the turn's `details.msg-info` (type, from, to, written by, state, reads,
  sent, Spin off, Thread, Move);
- the summary is the only tab stop the header adds, with its accessible name;
- `.move-pick` sits in the header; the To do mark and Waiting on you buttons are outside the `details`;
- a hostile model name or address stays text.

Existing tests that read `p.meta`, `.spin-off`, `.thread-focus` or `.move-pick` by position are updated to the new places
(`ThreadsOnThePageTests`, `SpinOffAndMovePagesTests`, `OneMessageViewAndOneComposerTests` and the others a build finds).

## Version

`VersionPrefix` patch bump after 072's 0.77.0 and the Antigravity runner's 0.77.2 (0.77.3): a page change, no breaking contract.
