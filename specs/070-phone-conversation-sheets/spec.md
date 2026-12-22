# Feature 070: a conversation on a phone

**Asked for:** exchange #359 ("I can't see the version number, the to-do list is hidden … I think we need to fix the to-do list
placement and those other sections above the conversation. Can we expose these things as pop-ups? Place the activation buttons
somewhere that makes sense on a small screen"). Option A of the mockups chosen on exchange #360. Mockups:
`artifacts/mockups/359-mobile/` (`a/a1-rest.png` to `a/a6-find.png`; today in `before/`), placed in conversation `Mobile-ui` as
`mock-A1-at-rest.png` to `mock-A4-details.png`. Device: a Pixel 8 Pro in Chrome, 448 by 997.

**A phone** below is a window narrower than 37.5rem, the console's existing phone width. A tablet and a desktop are unchanged.

## User stories

1. **The person sees which build is running, on every page, with no tap** (P1). They tell an install has taken by it.
2. **The person reads a conversation with the whole screen**, and opens what waits on them, the linked conversations and the
   conversation's details from buttons by their thumb (P1).
3. **The person finds the to-dos and questions waiting on them, each with its exchange number**, steps through them, and jumps
   to one (P1).

## Requirements

### Version

- **FR-001** On a phone the top bar shows the console's version, under the time it was read where the top bar shows
  that time, as `Web 0.76.0` (the build's own number), on every page with a top bar (a conversation framed in a roadmap item has none). Nothing else in the top bar is lost to it. A tablet
  and a desktop show the same build as `parley-web-ui 0.76.0`.

### The conversation page at rest

- **FR-002** On a phone the conversation page has no bar above the transcript: the *Waiting on you* pill and the dots menu are
  not drawn there, and the side panel is never offered, opened or remembered as open. The strip of ticks stays. A
  conversation framed in a roadmap item is the exception: it has no top bar for Find to go to, so it keeps its panel and
  its strip of commands, and has no sheets.
- **FR-003** Three buttons sit in one row just above the message box: **Waiting on you** with the number waiting, **Linked**
  with the number of linked conversations, and **Details**. A count of nothing is not drawn. Linked is drawn only when there is a
  linked conversation. On a destroyed conversation only Linked and Details are drawn.
- **FR-004** Find is a magnifier in the top bar. Pressed, the top bar becomes a search field with today's Find and filter, and,
  on a phone only, up and down arrows that step through the matches. A close button returns the bar. The keyboard never
  covers the field.
- **FR-005** Who to write to stays on the message box, and nowhere else on a phone.

### The sheets

- **FR-006** Each button opens its own sheet from the bottom of the screen, over a dimmed page. It closes with its X, a swipe
  down, a tap on the dimmed part, Escape, and the phone's Back, which closes the sheet and stays on the conversation. Focus
  moves into the sheet when it opens and back to its button when it closes. A jump made inside an open sheet (Next, Previous,
  a tick, a link) keeps the sheet open, and closing it leaves the page at the message jumped to.
- **FR-007** A sheet covers the message box while it is open. The unsent words in the box are kept.
- **FR-008** A sheet is no taller than the window less the top bar, and scrolls inside itself.
- **FR-009** Every row and button that can be tapped in a sheet is at least 48 pixels tall. Only the console's own colours are used.

### Waiting on you

- **FR-010** The sheet lists what waits on the person in this conversation, grouped by agent with each agent's count. Each line
  shows the start of the message (two lines at most, cut with an ellipsis) and, under it, **Exchange #N**. A to-do is tagged
  *To do* and says **from the Result of exchange #M**. A question says it is a question.
- **FR-011** *Previous* and *Next* step through the waiting messages in the transcript, as they do today, and say where they are
  (*1 of 3*).
- **FR-012** Under those, **In other conversations** lists what waits on the person in the project's other conversations, each
  with its conversation and exchange number, linking there.
- **FR-013** Tapping a line closes the sheet and scrolls to that message, with the message box back.
- **FR-014** With nothing waiting, the button is drawn without a count and the sheet says nothing waits on you here.

### Linked

- **FR-015** The sheet lists the conversation this one was spun off from or made by a move out of, and the conversations started
  from this one, each a link, saying which.

### Details

- **FR-016** The sheet holds what the panel's top holds today: the conversation's name, its roadmap item, and Files, Media,
  Export, Spin off and Move. Under them, *Searched the history* when there is any. At its foot, the console's version.

### Kept as it is

- **FR-017** Every message keeps its meta line, with its exchange number, and every act a message offers.
- **FR-018** Agent-written text in a sheet is drawn as text, escaped as everywhere, and never as markup or a link it did not come
  with from the console.
- **FR-019** With no script, a phone shows the sections in the page, as plain content under the transcript, so nothing is lost.
- **FR-020** A tablet and a desktop are unchanged, the side panel and its remembered state included, except that the waiting
  lines in the panel name their exchange numbers too (FR-010, FR-012).

## Success criteria

- **SC-001** At 448 by 997, a conversation page shows the version, the transcript from the top bar to the three buttons, and no
  section above the transcript.
- **SC-002** From a conversation page, each waiting to-do is two taps away: the button, then the line.
- **SC-003** The phone audit (`parley-screens audit`) reports no new problem on the conversation page at 360, 412 and 448, at
  normal and at 130% text.
- **SC-004** Every waiting line in the sheet names its exchange number.

## Assumptions

- *Linked* counts the conversation this one came from and those started from it.
- What *In other conversations* lists is today's (`_WaitingElsewhere`), with the exchange number added.
- Landscape on a phone is wider than 37.5rem, so it keeps the tablet layout, as today.

## Out of scope

- The terminal; the Inbox and other pages (only the version in the top bar changes there).
- The exchange number missing from a message in a nested thread (exchange #359): its cause is not yet known, and is followed up
  separately when the person's screenshot arrives.
