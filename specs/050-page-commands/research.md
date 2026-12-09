# Research: Where a page puts its commands

## Where the commands are drawn

- **Decision**: the server keeps drawing them once, in the side menu; a script moves that one section into the page.
- **Rationale**: every page already gives its commands to the layout through one `Actions` section, and many tests read
  them there. Moving the one section keeps one form, panel and handler for each command (FR-006). With script off, or if
  the script fails, the commands stay where they work today (FR-010).
- **Alternatives**: drawing the section in the content on the server (it lands above each page's title, which differs
  from page to page, and Side menu would then need the script instead); drawing it twice and hiding one (two forms with
  the same ids and two handlers for every command).

## Avoiding a flash

- **Decision**: the head script sets `data-commands` before the stylesheet, CSS hides the side menu's section while a
  layout other than Side menu is chosen, and the placer runs inline straight after `</main>`, before the first paint
  of an ordinary page.
- **Alternatives**: running on `DOMContentLoaded` (a visible jump on a slow page).

## Panels inside a strip that scrolls sideways

- **Decision**: a panel is placed `position: fixed` against the window under its button when it opens, clamped inside
  the window, left of a pinned graph and below the header, and placed again whenever the window changes size. Recorded in #189's notes: a sideways-scrolling strip clips anything drawn outside it.
- **Alternatives**: a mask or `overflow: visible` (the row then cannot scroll).

## The default with no choice

- **Decision**: Main + More, the person's choice on #200.
