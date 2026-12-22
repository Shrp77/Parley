# Tasks 070: a conversation on a phone

Plan: [plan.md](plan.md). Watch each new test fail first.

## Version (US1)

- [x] T001 Test: the layout draws the version with its long and short labels. Then `_Layout.cshtml` `.build` with
  `long-label`/`short-label`, and remove the phone rule that hides `.build` (`components.css` ~2979). Later: a page with
  no time read shows the version under the project's name instead (`.build-under`), so the name keeps its width.

## Exchange numbers in the waiting list (US3)

- [x] T002 Test: a waiting question's line says `Exchange #N`; a to-do's says `Exchange #N` and `from the Result of exchange #M`;
  agent text in the line stays escaped. Then `_Side.cshtml`.
- [x] T003 Test: a line in other conversations names its exchange. Then `_WaitingElsewhere.cshtml`.
- [x] T004 CSS: the start of a waiting line is cut at two lines.

## The dock and the sheets (US2, US3)

- [x] T005 Test: on a conversation page the dock is drawn with *Waiting on you* (count when waiting), *Linked* (only with a
  link, with its count) and *Details*; a destroyed conversation draws Linked and Details only. Then draw `.phone-dock` in
  `Detail.cshtml` above the composer, `hidden` until the script shows it.
- [x] T006 The pops script: buttons from `.panel-strip [data-pop], .phone-dock [data-pop], [data-pop-topbar]`; the new
  `linked` pop; `offer()` and the dock's counts follow the followed region.
- [x] T007 CSS on a phone: the bottom sheet, its scrim, handle and X; `linked` shows `.convo-links`; `about` shows
  `.convo-head`, `.history-searches` and the version footer; 48px rows; the pinned strip hidden in a conversation.
- [x] T008 Closing: X, scrim, Escape (existing), Back through `pushState`/`popstate`, swipe down on the handle; a waiting
  line's jump puts the sheet away. Focus in and back.
- [x] T009 The panel is closed on a phone whatever is remembered, and a phone never writes the remembered value (a page
  framed in a roadmap item excepted, FR-002).

## Find in the top bar (US2)

- [x] T010 Test: the layout draws the top-bar magnifier only when `ViewData["TopBarFind"]` is set; Detail sets it. Then draw it.
- [x] T011 CSS and script: on a phone `find` lays `.find` and `#filter` over the top bar with a close button.

## No script (FR-019)

- [x] T012 CSS: on a phone with the panel open (no script), the panel sits under the transcript.

## Proof

- [x] T013 A screenshot round `tools/Parley.Screens/rounds/070-phone-sheets` at 360, 412 and 448 (rest, each sheet, find) and
  the phone audit at normal and 130% text; tablet and desktop shots of the conversation to show them unchanged.
- [x] T014 `VersionPrefix` 0.76.0; `surfaces/web-console.md` one line on the phone's sheets; docs that describe the
  conversation page on a phone.
- [ ] T015 `dotnet build`, `pwsh scripts/test.ps1`, `Parley.Web.Tests`, then three code reviewers (design, maintainability,
  performance and security), then the 3x Green gate.
