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

**D4. Stacking.** This branch is on `fix/name-the-conversation`, which is on feature 073. The conversation page is redesigned
next (exchange #386), so the strip and the bar are partials of their own, and nothing else on the page moves.

**D5. Version.** The next minor above the branch it merges after. No protocol or schema change.
