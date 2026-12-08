# Tasks: Where a page puts its commands

- [x] T001 Head script reads `parley.commands` and sets `data-commands` (`_Layout.cshtml`).
- [x] T002 CSS hides the side menu's section while a layout other than Side menu is chosen (`components.css`).
- [x] T003 The placer: find the section, place it by layout on a list page and a conversation, fall back to the side menu
      on failure (`_Layout.cshtml`).
- [x] T004 Main + More: the main command, the More menu holding the rest, closing on outside tap, Escape and a pick.
- [x] T005 Panels placed against the window when opened from the strip or More; a conversation's popped box under the
      pinned strip (`--cmd-h`).
- [x] T006 The existing outside-tap and Escape handlers and the timed reload's guard see both homes.
- [x] T007 CSS for Toolbar, Pinned bar, With the filters and Main + More at desktop, tablet and phone widths; a
      conversation's order (Waiting on you, This conversation, Who to write to, Find, Show only some, Open the panel).
- [x] T008 Settings: the Page commands card, five tiles with the approved pictures, stored and applied at once.
- [x] T009 Tests: the card and its default; the head read and its values; the placer's fallback and guards.
- [ ] T010 Screens of every page with commands in each layout at three widths; compare with the mockups.
- [x] T011 Version 0.70.12 in `Directory.Build.props` and `CLAUDE.md`; CLAUDE.md State line for 050.
- [ ] T012 Review gate (three lenses, three clean runs each), smoke green, docs and the site agent.
