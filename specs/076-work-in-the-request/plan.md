# Plan 076: what an agent is working on is shown inside the request it is for

Spec: [spec.md](spec.md). Tasks: [tasks.md](tasks.md). Approved look (untracked, main checkout):
`.scratch-373/round2/boards/round2-board-dark.png`; its `notes.md` explains each frame, `round2.css` and `html/` are the source.
The person's one change: the message box is at the bottom of the screen in every frame.

## Decisions

**D1. One reading, in `Parley.Client/Views`**, beside `NotWorkingHere`: for a conversation's export, the registries and the
wait-for graph, it answers, for each open Request, which agents are at work on it, by turn or by helpers, and which owe a word
and are not working. Web and terminal draw it; neither decides. `NotWorkingHere`, `WorkNow` and `Activities` already hold the
parts: extend them, do not add a second rule for "busy".

**D2. The choices sent with the approved boards**: *Show* turns the filter on; the filter keeps each working Request's latest
reply; Requests between agents get the strip; *Start it* moves into the strip.

**D3. The message box.** `.composer` is `position: sticky; bottom: 0`, which reaches the window's edge only when the page is
longer than the window. The conversation page becomes a column at least as tall as the room it has, and the box takes the
space left above it. No fixed position: sticky, the folded box, `--composer-h` and the phone's bar of pages keep working.
Measure it in a real browser at the three sizes of SC-003; a style rule read in a test is not proof.

**D3a. What differs from the spec's words or the boards, and why.**

- *Being worked on* is a tick, because the filters beside it are ticks a script works and not links. The bar's *Show* and *Show
  everything* are links to `working=true` in the address, which the server draws, so the filter works with no script (FR-007).
- The filter keeps every Request with a strip, worked on or stopped. Notes and placed files are hidden while it is on.
- The bar says who stopped as well as who is at work, since a strip can be far off screen. It reads the strips' own list, so the two
  cannot differ, and where a strip says only that an agent may not be working, the bar says no more.
- "At work" is read from what an agent holds (SPEC.md §5.0), not from who waits on whom, so a progress note does not take the strip
  away. An agent that holds nothing here and owes a word on its own Request is said on that one.
- An agent that stopped after the person's reply is said to have read the reply, not the Request the strip is on.
- The whole row opens the list of helpers, not only its chip, so the target is large on a phone.
- The live refresh holds the first entry that starts in the upper half of the screen, because a strip grows at the foot of the entry
  above it. Where none starts there, the entry that fills that half is what is being read, and is held as before.
- The strip and the bar are not live regions: a screen reader would read them again each minute. The page's own announcer is used.
- On a tablet an open panel is above the conversation. It is held to 45% of the window's height and scrolls in itself, and with no
  script it comes after the conversation, as on a phone. Otherwise a project with many agents pushed the message box off the screen.
- The terminal keeps the notice about an agent's setup at the end of the conversation, with its command. It is an act of the
  person's, not who is working. An agent that stopped is said beside its name in the room column, which does not scroll with the
  conversation, so the terminal has no bar.

**D4. Stacking.** This branch is on `fix/name-the-conversation`, which is on feature 073. The conversation page is redesigned
next (exchange #386), so the strip and the bar are partials of their own, and nothing else on the page moves.

**D5. Version.** The next minor above the branch it merges after. No protocol or schema change.
