# Plan 070: a conversation on a phone

Spec: [spec.md](spec.md). Mockups: `artifacts/mockups/359-mobile/a/` (git-ignored; Option A, chosen on exchange #360).

## Where it lives

Only `src/Parley.Web`: `Pages/Shared/_Layout.cshtml`, `Pages/Conversations/Detail.cshtml`, `_Side.cshtml`,
`_WaitingElsewhere.cshtml`, `Brand/components.css`. No protocol, schema, broker or terminal change. A phone is
`max-width: 37.49rem`, the console's existing phone query.

## The approach: the pops become sheets

The page already has what Option A needs. A closed panel's icons each *bring out* one part of the panel: the page gets
`data-pop="<name>"` and CSS shows only that part of `#panel-body` (`Detail.cshtml` script near line 2165). Today a phone
draws that part dropping from the top. This feature keeps that one mechanism and changes, on a phone only:

1. **Where the buttons are.** A new row, `.phone-dock`, drawn by the server in `.convo-main` just above the composer, holds
   three `data-pop` buttons: `waiting` (*Waiting on you* + count), `linked` (*Linked* + count) and `about` (*Details*). It is
   shown only on a phone. The pops script takes its buttons from `.panel-strip [data-pop], .phone-dock [data-pop]` (and the
   top bar's Find), so open, close, Escape, `aria-expanded` and `offer()` stay one implementation.
2. **How a part is shown.** On a phone `.panel-closed[data-pop] .panel-body` is a bottom sheet: fixed to the bottom, full
   width, top corners rounded, `max-height: calc(100dvh - var(--frame))`, scrolling inside, above the composer and the
   bottom bar, over a scrim. A handle and an X head it (drawn once in `#panel-body`, shown only on a phone while popped).
3. **The pinned strip goes on a phone.** The placer still moves the commands into the page; on a phone CSS hides the pinned
   strip (every `.page-commands`, and a rail's `.panel-strip`, on a `.sheets` page). Each of its commands has a new home: *Waiting on you*, *Linked*
   and *Details* in the dock, *Find* and *Show only some* in the top bar's search, *Who to write to* on the composer, *Open
   the panel* nowhere (FR-002).
4. **The panel is never open on a phone.** The inline script and `apply()` treat a phone as closed whatever is remembered,
   and never write the remembered value from a phone. A tablet and a desktop keep `parley-convo-panel(-narrow)` as today.
   A page framed in a roadmap item (`body.embed`) is excepted (FR-002): it gets no `.sheets`, so the remembered value
   applies and is written as on a wider window.

### The sheets' contents

- `waiting`: `.waiting-on-you` and `#elsewhere`, as today, plus the exchange numbers below.
- `linked` (new pop name): `.convo-links`. Linked's count is the number of links, drawn by the server on the button.
- `about`: `.convo-head` (name, roadmap item, Files, Media, Export, Spin off, Move), and on a phone also
  `.history-searches` and a version footer in Settings' words (`parley-web-ui 0.76.0, speaking protocol 0.30`, drawn in
  `#panel-body`, shown only on a phone).
- `find`: on a phone, not a sheet: `.find` laid over the top bar (fixed at the top, as tall as its content and never
  taller than the window, scrolling inside), with a close button, a step (Previous, Next and "N of M found", which keeps
  its message across a follow and a filter change) and a Show only some button that unfolds `#filter` under it. Opened by a magnifier the layout draws in the top bar when the
  page sets `ViewData["TopBarFind"] = true`, shown only on a phone.

### Exchange numbers in the waiting list (FR-010, FR-012)

`_Side.cshtml`'s waiting line adds, under the start of the message, `Exchange #N` and, for a to-do,
`from the Result of exchange #M` (`question.TodoFrom`). `_WaitingElsewhere.cshtml` adds `exchange #N` to each line. The
start of the message is cut at two lines by CSS (`-webkit-line-clamp: 2`). These lines show at every width: the side panel
on a tablet and a desktop gains the same numbers. That is the one change outside a phone, and FR-020 is worded for it.

### Closing a sheet (FR-006)

- X, a tap on the scrim, Escape: `putAway()`, focus back to the button.
- While a sheet other than Find is out, everything beside its line of ancestors is `inert`, apart from the scrim and a
  `<dialog>` beside them (every dialog on the page is a child of `main`), so neither a tap nor Tab reaches a control under the dimmed page; closing gives it back.
- Back: opening a sheet on a phone pushes one history entry marked `{parleySheet: name}`. A `popstate` that arrives on an
  entry with no such mark (read from `history.state`, not the event) is Back, and closes the sheet; the page stays.
  Closing it by any other way gives the entry back with `history.back()`, only when the current entry is the sheet's own,
  so the next Back leaves the page rather than reopening the sheet. While the page posts a form (Mark as done, Close, a
  Send with files), a move through the history would cancel the post, so the page sets a posting flag, and a sheet
  closed then only takes its mark off and gives nothing back; a jump from a waiting line still lands, as a move within
  the page cancels nothing. Only a new page (or a page brought back from the back-forward cache) clears the flag. A
  Back, a Forward or the browser's Stop may have cancelled the post, but the page cannot tell: a Back pressed a few
  milliseconds after the tap looks to the page like one that cancelled the post, yet leaves it going, and a flag
  cleared there let the next sheet closed cancel it. Kept on after a cancelled post, the flag only costs each sheet
  closed until the page is loaded again one Back that stays on the page (after a jump inside the sheet, that Back takes
  the jump's message off the address).
- A jump inside an open sheet (Next or Previous in Waiting on you, a tick or a link in the transcript with Find open) does
  not add an entry: `toHash()` replaces the sheet's entry with the jump (`location.replace`, a real fragment navigation, so
  the message is scrolled to and becomes `:target`) and puts the sheet's mark back on it. A `jumping` flag covers a
  browser that fires `popstate` during that replace. The last jump is kept (`landed`), a step to the message already in
  the address too.
- Leaving the sheet's entry is a history traversal, and a browser restores the scroll the entry it lands on saved (for a
  freshly loaded conversation, the top, smoothly). So `history.scrollRestoration` is set to `manual` just before the
  push, which the sheet's entry inherits, and closing never moves the page by itself. After the traversal, in a
  `setTimeout` (a jump made inside `popstate` keeps its address but loses its scroll and `:target` to the rest of the traversal), `settleSheet()` sets
  restoration back to `auto` and, if a jump was kept, puts it back on the address and scrolls to the message with an
  instant scroll (`behavior: "instant"`), so it is `:target` again; the address's own scroll would be smooth. A jump still
  sliding when the sheet closed (Find's tick, Next) would carry on past the message, and Edge lets no scroll stop it, an
  instant one included, so `landOn()` first keeps the root from scrolling (`overflow: hidden`) for one frame, which ends
  the slide, and lands in the next frame, once that is lifted. (The live follow redraws the
  transcript and so drops `:target` on any page at any width; that is older than this feature and not handled here.)
- A load of the page (a reload, or coming back from another page) keeps `history.state` but opens no sheet, and so does
  Forward onto the entry of a sheet already closed, so a mark found on load, or arrived on with no sheet out, is cleared
  (`unmark()`, the one place that does it); otherwise the next sheet's Back
  would land on it and be taken for a jump inside a sheet.
- For 450 ms after a sheet or Find's bar closes (`quietMs`) taps are let go by: the page moves under the finger that
  closed it, and the second tap of a double tap would otherwise land on whatever comes there, a one-press Mark as done or
  Close among them. Only a pointer's click is dropped (trusted, `detail` above 0): a key's click lands where focus is, and
  the page's own clicks, such as `reveal()` lifting the filter for a waiting line's message, still go through.
- Swipe down: pointer events on the handle and the sheet's head; a drag down of more than 25% of the sheet's height, or a
  fast flick, closes it; less springs back.
- Tapping a waiting line: `putAway(href)`, which takes the sheet's mark off its entry and lands on the message at once
  through `landOn()` (replacing the entry with the jump, not sliding the transcript under the finger), so one entry is left and Back never reopens the sheet. The entry before it keeps `manual` restoration, so Back to
  it leaves the scroll alone (it cannot be reached to reset). A line for the message already in the address gives the
  entry back instead and lands on it: replacing the entry with that same address changes nothing and, when no jump was
  made inside the sheet, would leave a Back that goes nowhere.

### The draft (FR-007)

The composer is covered, not removed or re-rendered, so its text stays; the existing draft store keeps it too.

### The version (FR-001)

`_Layout.cshtml`: `.build` becomes `<span class="long-label">parley-web-ui</span><span class="short-label">Web</span> 0.76.0`
(the console's existing long/short label pair), and the phone rule that hides `.build` is removed. The stamps column takes
both lines, as the mockup shows.
A page with no time read would give the version line the project's width, so on a phone there the stylesheet draws
a second copy, `.build-under`, under the project's name in `.where`, and hides the one in the stamps: one of the two
is drawn, never both.

### No script (FR-019)

With no script the inline script never runs, so the panel is open. On a phone CSS orders `.convo-panel` after `.convo-main`
in the grid, so its sections are plain content under the transcript, and the dock, the sheet chrome and the top-bar
magnifier stay hidden (the dock and the magnifier are drawn `hidden` and shown by the script; the stylesheet hides
the scrim and the sheet's head and foot until a sheet is out).

## Tests

- `Parley.Web.Tests`: the dock is drawn with its three buttons and counts (none waiting, a to-do, links, a destroyed
  conversation); the waiting list names `Exchange #N` and the to-do's `exchange #M`; `#elsewhere` lines name their
  exchange; agent text in a waiting line is escaped; the layout draws the short and long version labels; the top-bar Find is
  drawn only when the page asks.
- The phone audit and screenshots: `tools/Parley.Screens` rounds at 360, 412 and 448, normal and 130% text, at rest and with
  each sheet open (SC-001, SC-003). A WebUi (Playwright) test for open, Back, Escape and scrim close if the suite has the
  harness for it (`tests/Parley.WebUi.Tests`).

## Version

A new feature in shipped behaviour: the minor, **0.76.0**.

## Risks

- The placer and the pops script are shared with every layout choice on Settings (feature 050). Each layout must still work
  on a tablet and a desktop; the phone hides the placed strip only inside a conversation.
- `--composer-h` and `--bar-h` already exist and are what the sheet and the dock sit on.
- The followed region is replaced as the conversation follows; the dock's counts must update with it (the script's `offer()`
  already observes `#panel-body`; the dock's counts are read from it, not only drawn once).
